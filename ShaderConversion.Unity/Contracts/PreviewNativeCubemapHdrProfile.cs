using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        /// <summary>Reads an explicit single-view diagnostic that retains the complete native cubemap HDR material group.</summary>
        /// <param name="convertedArtifactBytes">Bounded converted artifact containing the exact report member and its stored local Materials.</param>
        /// <param name="report">Its complete conversion report with exact member and signed Shader PathID.</param>
        /// <returns>An explicit non-instanced single-pass contract requiring diagnostic FPFC registration.</returns>
        /// <exception cref="InvalidDataException">Typed metadata, ownership, resource assignment or converted cohort differs.</exception>
        /// <exception cref="NotSupportedException">The converted artifact is outside the supported preview schema or pass profile.</exception>
        /// <remarks>Requires the exact complete 2018 source/converted cohort, authored Cube/tint/exposure/rotation packing,
        /// and every stored local Material owner assigning a local Cubemap with no saved decode override.
        /// The current native Material copy retains the original $Globals; no decoder value is read or supplied by this reader.
        /// Original decoder bits, native resource association and GPU delivery require separate target-player evidence.</remarks>
        public static PreviewMonoShaderContract ReadNativeCubemapHdrDiagnostic(byte[] convertedArtifactBytes, ShaderConversionReport report)
        {
            var contract = Read(convertedArtifactBytes, report);
            Require(report.OriginalProgramCount == 4 && report.OutputProgramCount == 8 && report.StageConversions.Count == 4
                && contract.PassIndex == 0 && contract.PrimaryPassCount == 1 && contract.AuthoredSubshaderPassCounts.SequenceEqual(new[] { 1 })
                && contract.LightMode == "" && contract.AuthoredFallback == "" && contract.HasNonInstancedViewer
                && !contract.OriginalSpsView && !contract.Original2021DiagnosticView && contract.RequiredViewerKeywords.Length == 0
                && contract.Textures.Length == 1 && contract.Textures[0].Name == "_Tex" && contract.Textures[0].Dimension == 4,
                "Unqualified native cubemap HDR diagnostic cohort");
            var group = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals");
            Require(MatchesCubemapLayout(group), "Unqualified native cubemap HDR Globals packing");
            var decode = report.RuntimeRequirements.Where(requirement => requirement.Kind == "OriginalCubemapHdrDecode").ToArray();
            var native = report.RuntimeRequirements.Where(requirement => requirement.Kind == "NativeGlobalBuffer").ToArray();
            Require(decode.Length == 1 && decode[0].BindingName == "_Tex_HDR" && decode[0].SubShaderIndex == 0 && decode[0].PassIndex == 0
                && native.Length == 1 && native[0].NativeBuffer != null && native[0].NativeBuffer.SourceBufferName == "$Globals"
                && native[0].NativeBuffer.ByteSize == group.Bytes && native[0].NativeBuffer.Members.Count == 3
                && native[0].NativeBuffer.Members.Count(member => !member.IsMaterialProperty) == 1
                && native[0].NativeBuffer.Members.Any(member => !member.IsMaterialProperty && member.Parameter.Semantic == "_Tex_HDR"
                    && member.Parameter.ByteOffset == group.Bytes - 48 && member.Parameter.ComponentCount == 4 && member.Parameter.MatrixRows == 0
                    && member.Parameter.ArrayCount == 0 && member.Parameter.NumericType == UnityShaderNumericType.Float32),
                "Native cubemap HDR diagnostic lacks its exact decode/native-group report");
            var manager = new AssetsManager();
            try
            {
                var bundle = manager.LoadBundleFile(new MemoryStream(convertedArtifactBytes, false), "cubemap-hdr-preview.bundle", true);
                var index = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count)
                    .Single(i => bundle.file.GetFileName(i) == report.SerializedFile);
                var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                Require(assets.file.Metadata.TypeTreeEnabled && assets.file.Metadata.UnityVersion ==
                    (group.Bytes == 80 ? "2018.1.6f1" : "2018.3.5f1"),
                    "Native cubemap HDR diagnostic requires its exact typed 2018 member");
                var tree = manager.GetBaseField(assets, assets.file.GetAssetsOfType(AssetClassID.Shader).Single(info => info.PathId == report.ShaderPathId));
                var props = Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props");
                bool Property(string name, int type) => props.Count(property => Get(property, "m_Name").AsString == name && Number(property, "m_Type") == type) == 1;
                var texture = props.SingleOrDefault(property => Get(property, "m_Name").AsString == "_Tex");
                Require(props.Count == 4 && Property("_Tint", 0) && Property("_Exposure", 3) && Property("_Rotation", 3)
                    && Property("_Tex", 4) && Number(Get(texture, "m_DefTexture"), "m_TexDim") == 4
                    && Items(tree, "m_NonModifiableTextures").Count == 0,
                    "Native cubemap HDR diagnostic requires exact authored properties without nonmodifiable overrides");
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => manager.GetBaseField(assets, info))
                    .Where(material => Number(Get(material, "m_Shader"), "m_FileID") == 0
                        && Get(Get(material, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                var cubes = new HashSet<long>(assets.file.GetAssetsOfType(AssetClassID.Cubemap).Select(info => info.PathId));
                Require(owners.Length != 0, "Native cubemap HDR diagnostic requires stored local Material owners");
                foreach (var material in owners)
                {
                    var saved = Get(material, "m_SavedProperties");
                    foreach (var bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs" })
                        Require(!Items(saved, bank).Any(entry => Get(entry, "first").AsString == "_Tex_HDR"),
                            "A stored Material overrides the cubemap decode field; native automatic resolution cannot replace it");
                    var assignments = Items(saved, "m_TexEnvs").Where(entry => Get(entry, "first").AsString == "_Tex").ToArray();
                    Require(assignments.Length == 1, "Every cubemap HDR owner must retain its exact authored Cube assignment");
                    var pointer = Get(Get(assignments[0], "second"), "m_Texture");
                    Require(Number(pointer, "m_FileID") == 0 && cubes.Contains(Get(pointer, "m_PathID").AsLong),
                        "Native cubemap HDR requires an existing report-member local Cubemap, not a default/external substitute");
                }
                contract.NativeMaterialGlobals = group.Bytes == 80 ? NativeMaterialGroup.CubemapHdr80 : NativeMaterialGroup.CubemapHdr96;
                return contract;
            }
            finally { manager.UnloadAll(); }
        }

        internal static bool IsNativeCubemapHdrMaterialGlobals(PreviewMonoShaderContract contract)
        {
            if (contract == null || contract.PassIndex != 0 || contract.PrimaryPassCount != 1 || contract.LightMode != ""
                || !contract.HasNonInstancedViewer || contract.MaterialPassSelection != null || contract.OriginalSpsView
                || contract.Original2021DiagnosticView || contract.SinglePassNativeInputs
                || contract.Report.OriginalProgramCount != 4 || contract.Report.OutputProgramCount != 8
                || contract.Report.StageConversions.Count != 4 || contract.RequiredViewerKeywords.Length != 0
                || contract.Textures.Length != 1 || contract.Textures[0].Name != "_Tex" || contract.Textures[0].Dimension != 4
                || contract.Report.RuntimeRequirements.Count(requirement => requirement.Kind == "OriginalCubemapHdrDecode") != 1) return false;
            return MatchesCubemapLayout(contract.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals"));
        }

        private static bool MatchesCubemapLayout(Buffer group)
        {
            if (group == null || (group.Bytes != 80 && group.Bytes != 96) || group.DeferredOriginalInstancing
                || group.Fields.Length != 4) return false;
            int decode = group.Bytes - 48;
            bool Has(string name, int offset, int width) => group.Fields.Count(field =>
                field.Name == name && field.Offset == offset && field.Components == width && field.Rows == 0
                && field.ArraySize == 0 && field.Count == 1 && field.Type == 0) == 1;
            return Has("_Tex_HDR", decode, 4) && Has("_Tint", decode + 16, 4)
                && Has("_Exposure", decode + 32, 1) && Has("_Rotation", group.Bytes == 80 ? 68 : 32, 1);
        }

    }
}
