using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal static readonly IReadOnlyDictionary<string, int> PanoramicPropertyTypes = new Dictionary<string, int>(StringComparer.Ordinal)
        { ["_Tint"] = 0, ["_Exposure"] = 3, ["_Rotation"] = 3, ["_MainTex"] = 4,
            ["_Mapping"] = 2, ["_ImageType"] = 2, ["_MirrorOnBack"] = 2, ["_Layout"] = 2 };
        private static readonly string[] PanoramicFields = { "_MainTex_HDR:48:4:0", "_Tint:64:4:0", "_Exposure:80:1:0",
            "_Rotation:84:1:0", "_MirrorOnBack:88:1:2", "_ImageType:92:1:1", "_Layout:96:1:1" };
        private static string PanoramicFieldKey(Field field) => field.Name + ":" + field.Offset + ":" + field.Components + ":" + field.Type;
        private static string PanoramicFieldKey(RuntimeBufferParameter field) => field.Semantic + ":" + field.ByteOffset + ":" + field.ComponentCount + ":" + (int)field.NumericType;

        /// <summary>Reads an explicit single-view panoramic diagnostic while retaining Unity's complete native material group.</summary>
        /// <param name="convertedArtifactBytes">Bounded artifact with the report's exact Shader and stored local Material owners.</param>
        /// <param name="report">Complete converted report for the measured 2018.1.6f1 panoramic layout.</param>
        /// <returns>A static-mesh FPFC contract with native Bool32/Int32 controls and the associated Texture2D HDR decoder.</returns>
        /// <exception cref="ArgumentNullException">Either argument is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">The exact cohort, layout, properties or local resource ownership differs.</exception>
        /// <exception cref="NotSupportedException">The bounded artifact is outside the supported preview schema.</exception>
        /// <remarks>Default Read remains strict. No Float-to-integer conversion, Boolean normalization or HDR coefficients are supplied.
        /// The native Material copy owns the complete $Globals112 group. Original words and GPU delivery require target-player evidence.</remarks>
        public static PreviewMonoShaderContract ReadNativePanoramicDiagnostic(byte[] convertedArtifactBytes, ShaderConversionReport report)
        {
            if (convertedArtifactBytes == null || report == null) throw new ArgumentNullException();
            Require(HasNativePanoramicReport(report), "Unqualified native panoramic report");
            return WithMaterialTree(convertedArtifactBytes, report, (tree, assets, manager) =>
            {
                Require(assets.file.Metadata.UnityVersion == "2018.1.6f1", "Native panoramic diagnostics require the exact 2018.1 schema");
                var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1
                    && Items(tree, "m_NonModifiableTextures").Count == 0, "Native panoramic authored topology or texture overrides differ");
                var properties = Items(Get(parsed, "m_PropInfo"), "m_Props");
                Require(properties.Count == PanoramicPropertyTypes.Count && PanoramicPropertyTypes.All(p => properties.Count(v =>
                    Get(v, "m_Name").AsString == p.Key && Number(v, "m_Type") == p.Value) == 1)
                    && Number(Get(properties.Single(p => Get(p, "m_Name").AsString == "_MainTex"), "m_DefTexture"), "m_TexDim") == 2,
                    "Native panoramic authored property types differ");
                var pass = Items(subs[0], "m_Passes")[0];
                var names = Items(pass, "m_NameIndices").ToDictionary(n => (long)Number(n, "second"), n => Get(n, "first").AsString);
                Require(Number(pass, "m_ProgramMask") == 6 && !Get(pass, "m_HasInstancingVariant").AsBool
                    && !Get(pass, "m_HasProceduralInstancingVariant").AsBool
                    && new[] { "progGeometry", "progHull", "progDomain" }.All(s => Items(Get(pass, s), "m_SubPrograms").Count == 0),
                    "Native panoramic stages or instancing differ");
                var expectedKeys = new[] { "", "UNITY_SINGLE_PASS_STEREO", SupportContract.Keyword, SupportContract.Keyword + ";STEREO_INSTANCING_ON" };
                foreach (var stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Items(Get(pass, stage), "m_SubPrograms");
                    Require(records.Count == 4 && new HashSet<string>(records.Select(record => string.Join(";", Keywords(record, names, true).OrderBy(k => k, StringComparer.Ordinal))), StringComparer.Ordinal).SetEquals(expectedKeys),
                        "Native panoramic complete source/converted selector cohort differs");
                }
                var contract = ReadTree(tree, report, true, nativeMaterialGroup: NativeMaterialGroup.Panoramic112);
                contract.NativeMaterialGlobals = NativeMaterialGroup.Panoramic112;
                Require(IsNativePanoramicMaterialGlobals(contract), "Native panoramic compiled layout differs from its report");
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => manager.GetBaseField(assets, info))
                    .Where(material => Number(Get(material, "m_Shader"), "m_FileID") == 0
                        && Get(Get(material, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                var textures = new HashSet<long>(assets.file.GetAssetsOfType(AssetClassID.Texture2D).Select(info => info.PathId));
                Require(owners.Length != 0, "Native panoramic requires stored local Material owners");
                foreach (var material in owners)
                {
                    var saved = Get(material, "m_SavedProperties");
                    foreach (var bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs" })
                        Require(!Items(saved, bank).Any(entry => Get(entry, "first").AsString == "_MainTex_HDR"), "Stored panoramic HDR override is unsupported");
                    foreach (string control in new[] { "_MirrorOnBack", "_ImageType", "_Layout" })
                        Require(Items(saved, "m_Floats").Count(entry => Get(entry, "first").AsString == control) == 1
                            && !new[] { "m_Colors", "m_TexEnvs" }.Any(bank => Items(saved, bank).Any(entry => Get(entry, "first").AsString == control)),
                            "Panoramic controls require their original Float property storage: " + control);
                    var assignments = Items(saved, "m_TexEnvs").Where(entry => Get(entry, "first").AsString == "_MainTex").ToArray();
                    Require(assignments.Length == 1, "Every panoramic owner requires its authored Texture2D assignment");
                    var pointer = Get(Get(assignments[0], "second"), "m_Texture");
                    Require(Number(pointer, "m_FileID") == 0 && textures.Contains(Get(pointer, "m_PathID").AsLong),
                        "Native panoramic requires the existing local Texture2D; defaults and external replacements are unsupported");
                }
                return contract;
            });
        }

        private static bool HasNativePanoramicReport(ShaderConversionReport report)
        {
            if (report == null || report.OriginalProgramCount != 4 || report.OutputProgramCount != 8 || report.StageConversions.Count != 4) return false;
            var groups = report.RuntimeRequirements.Where(r => r.Kind == "OriginalPanoramicMaterial").ToArray();
            if (groups.Length != 2 || groups.Any(r => r.SubShaderIndex != 0 || r.PassIndex != 0 || r.BindingName != "$Globals"
                || r.NativeBuffer == null || r.NativeBuffer.SourceBufferName != "$Globals" || r.NativeBuffer.ByteSize != 112)) return false;
            var members = groups.SelectMany(r => r.NativeBuffer.Members).ToArray();
            return members.Length == PanoramicFields.Length && members.All(m => m.Parameter.ArrayCount == 0 && m.Parameter.MatrixRows == 0
                    && m.IsMaterialProperty == (m.Parameter.Semantic != "_MainTex_HDR"))
                && new HashSet<string>(members.Select(m => PanoramicFieldKey(m.Parameter)), StringComparer.Ordinal).SetEquals(PanoramicFields);
        }

        internal static bool IsNativePanoramicMaterialGlobals(PreviewMonoShaderContract contract)
        {
            if (contract == null || !HasNativePanoramicReport(contract.Report) || contract.PassIndex != 0 || contract.PrimaryPassCount != 1
                || !contract.AuthoredSubshaderPassCounts.SequenceEqual(new[] { 1 }) || contract.LightMode != "" || contract.AuthoredFallback != ""
                || !contract.HasNonInstancedViewer || contract.OriginalSpsView || contract.Original2021DiagnosticView
                || contract.MaterialPassSelection != null || contract.SinglePassNativeInputs || contract.RequiredViewerKeywords.Length != 0
                || contract.Textures.Length != 1 || contract.Textures[0].Name != "_MainTex" || contract.Textures[0].Dimension != 2) return false;
            var groups = contract.Buffers.Where(b => b.Name == "$Globals").ToArray();
            return groups.Length == 1 && groups[0].Bytes == 112 && !groups[0].DeferredOriginalInstancing
                && groups[0].Fields.Length == PanoramicFields.Length && groups[0].Fields.All(f => f.Rows == 0 && f.ArraySize == 0 && f.Count == 1)
                && new HashSet<string>(groups[0].Fields.Select(PanoramicFieldKey), StringComparer.Ordinal).SetEquals(PanoramicFields);
        }
    }
}
