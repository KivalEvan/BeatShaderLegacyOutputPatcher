using System;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            // The scene proof owns the draw state, mesh, camera and material writers.
            internal static bool RigidShell(AssetTypeValueField shader, AssetTypeValueField material,
                string version, out string yawProperty)
            {
                yawProperty = null;
                try
                {
                    var schema = ShaderSerializationSchema.Read(shader);
                    var table = ShaderProgramLayout.Read(shader, schema.EntrySize, version, true);
                    var form = Field(shader, "m_ParsedForm");
                    var subs = Items(form, "m_SubShaders");
                    if (table.IsMixed || subs.Count != 1 || !material["m_Parent"].IsDummy && !NullPointer(material, "m_Parent"))
                        return false;
                    var passes = Items(subs[0], "m_Passes");
                    if (passes.Count != 1) return false;
                    var pass = passes[0];
                    if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6 ||
                        ShaderSerializationSchema.ProceduralInstancing(pass)) return false;
                    for (int i = 2; i < GraphicsStages.Length; i++)
                        if (!ShaderSerializationSchema.IsProgramStageEmpty(pass, GraphicsStages[i])) return false;

                    var names = ReadPassNames(pass);
                    string Name(long index) => ResolveName(names, index);
                    var vertices = IndexAuthoredStages(table, pass, "progVertex", Name, null, requireStereoCoverage: true, proveTiers: true);
                    var fragments = IndexAuthoredStages(table, pass, "progFragment", Name, null, requireStereoCoverage: true, proveTiers: true);
                    if (vertices.Count == 0 || vertices.Count != fragments.Count) return false;

                    var candidate = new Candidate { Schema = schema, EquivalentTiers = true };
                    var code = new byte[2][];
                    var plans = new OriginalSpiPipelineStagePlan[2];
                    string yaw = null;
                    foreach (var pair in vertices)
                    {
                        var vertex = pair.Value;
                        if (vertex == null || !fragments.TryGetValue(pair.Key, out var fragment) || fragment == null ||
                            Number(vertex, "m_ShaderRequirements") != Number(fragment, "m_ShaderRequirements")) return false;
                        var vs = ReadProgram(candidate, table, Name, vertex, 0);
                        var ps = ReadProgram(candidate, table, Name, fragment, (int)vs.ProgramType + 2);
                        if (System.Array.IndexOf(vs.Keywords, "INSTANCING_ON") >= 0 || System.Array.IndexOf(vs.Keywords, ProceduralKeyword) >= 0)
                            return false;

                        var layout = OriginalSpiPipelineSourceLayout.Read(vertex, Name, 1, true, false, false, vs.Dxbc);
                        var pixel = OriginalSpiPipelineSourceLayout.Read(fragment, Name, 0, true, false, false, ps.Dxbc);
                        var objectMatrix = ShellMatrix(Buffer(layout, "UnityPerDraw"), "unity_ObjectToWorld", 0);
                        var viewMatrix = ShellMatrix(Buffer(layout, "UnityStereoGlobals"), "unity_StereoMatrixVP", 2);
                        // The native per-draw transform starts at the beginning of its bank.
                        if (objectMatrix.Row != 0 || viewMatrix.Bank != layout.Plan.StereoBuffer) return false;

                        code[0] = vs.Dxbc;
                        code[1] = ps.Dxbc;
                        plans[0] = layout.Plan;
                        plans[1] = pixel.Plan;
                        var link = D3D11OriginalSpiPipelineSource.ValidateSharedViewportLink(code, plans);
                        if (link.RejectionKind == ProgramRejectionKind.Unsupported)
                            link = D3D11OriginalSpiPipelineSource.ValidateLink(code, plans, out _);
                        RequireLink(link);
                        var address = DxbcRigidShellProjection.RequireRigidPosition(vs.Dxbc, ps.Dxbc,
                            objectMatrix.Bank, objectMatrix.Row, viewMatrix.Bank, viewMatrix.Row);
                        if (!address.HasValue) continue;
                        var property = ShellYawProperty(layout, address.Value, form, material);
                        if (property == null || yaw != null && yaw != property) return false;
                        yaw = property;
                    }
                    yawProperty = yaw;
                    return true;
                }
                catch (UnsupportedShaderException) { return false; }
                catch (UnsupportedProgramException error) when (error.Kind == ProgramRejectionKind.Unsupported) { return false; }
            }

            private static (int Bank, int Row) ShellMatrix(OriginalSpsSourceBuffer bank, string semantic, int count)
            {
                RuntimeBufferParameter matrix = null;
                foreach (var member in bank.Layout.Members)
                {
                    var field = member.Parameter;
                    if (field.Semantic != semantic) continue;
                    Require(matrix == null && field.NumericType == UnityShaderNumericType.Float32 &&
                        field.ArrayCount == count && field.MatrixRows == 4 && field.ComponentCount == 4 &&
                        field.ByteOffset % RowBytes == 0 && field.ByteOffset >= 0 &&
                        field.ByteOffset <= bank.Layout.ByteSize - 4 * RowBytes * Math.Max(1, count),
                        "Shell matrix has an ambiguous or unsupported native layout");
                    matrix = field;
                }
                Require(matrix != null, "Shell lacks its native matrix");
                return (bank.Register, matrix.ByteOffset / RowBytes);
            }

            private static string ShellYawProperty(OriginalSpiPipelineSourceLayout layout, (int Bank, int Row, int Lane) address,
                AssetTypeValueField form, AssetTypeValueField material)
            {
                string name = null;
                foreach (var bank in layout.Buffers)
                {
                    if (bank.Register != address.Bank ||
                        bank.Layout.SourceBufferName is not ("$Globals" or "UnityPerMaterial")) continue;
                    foreach (var member in bank.Layout.Members)
                    {
                        var field = member.Parameter;
                        if (field.ByteOffset != address.Row * RowBytes + address.Lane * 4) continue;
                        if (name != null || field.NumericType != UnityShaderNumericType.Float32 ||
                            field.ArrayCount != 0 || field.MatrixRows != 0 || field.ComponentCount != 1) return null;
                        name = field.Semantic;
                    }
                }
                if (string.IsNullOrEmpty(name)) return null;
                AssetTypeValueField property = null;
                foreach (var field in Items(Field(form, "m_PropInfo"), "m_Props"))
                {
                    if (Text(field, "m_Name") != name) continue;
                    // Ordinary Float/Range, optionally hidden in the Inspector.
                    if (property != null || Number(field, "m_Type") is not (2 or 3) ||
                        (Number(field, "m_Flags") & ~1L) != 0) return null;
                    property = field;
                }
                if (property == null) return null;
                var value = Field(property, "m_DefValue[0]");
                var saved = Field(material, "m_SavedProperties");
                bool found = false;
                foreach (var group in saved.Children)
                    foreach (var pair in Array(group).Children)
                    {
                        if (Text(pair, "first") != name) continue;
                        if (found || group.FieldName != "m_Floats") return null;
                        value = Field(pair, "second");
                        found = true;
                    }
                return value.Value?.ValueType == AssetValueType.Float && !float.IsNaN(value.AsFloat) &&
                    !float.IsInfinity(value.AsFloat) ? name : null;
            }
        }
    }
}
