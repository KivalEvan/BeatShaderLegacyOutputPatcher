using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static partial class PackedStereoBlitRule
    {
        private const string CameraGroup = "UnityStereoGlobals";

        internal static bool HasSceneCameraBinding(Unity2021ShaderInspection inspection)
        {
            foreach (var settings in inspection.Parameters.Values)
            {
                foreach (var binding in settings.Bindings)
                    if (binding.Name == StereoBlitResult.FullscreenCameraBuffer) return true;
                foreach (var bank in settings.Groups)
                    if (bank.Name == StereoBlitResult.FullscreenCameraBuffer) return true;
            }
            return false;
        }

        // Each packed selector references a program and a separate parameter entry.
        // Keep all executable bytes and unrelated users of shared entries unchanged.
        internal static bool BindSceneCamera(AssetTypeValueField shader, string version, Unity2021ShaderInspection inspection,
            List<AssetTypeValueField> passes, IEnumerable<int> requested)
        {
            var moved = new HashSet<Unity2021PlayerVariant>();
            foreach (int index in requested)
            {
                if ((uint)index >= (uint)passes.Count) continue;
                var pass = passes[index];
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6) continue;
                try
                {
                    var pair = CameraStages(pass, inspection);
                    if (pair.Vertex != null) moved.Add(pair.Vertex);
                    if (pair.Pixel != null) moved.Add(pair.Pixel);
                }
                catch (UnsupportedShaderException) { }
            }
            if (moved.Count == 0) return false;
            var entries = new List<byte[]>(inspection.Entries);
            var keep = new HashSet<int>();
            foreach (var row in inspection.Variants)
                if (!moved.Contains(row)) keep.Add(row.ParameterIndex);

            // Serialized order, never hash set order. An unreferenced packed entry is invalid.
            var copies = new Dictionary<int, int>();
            foreach (var row in inspection.Variants)
            {
                if (!moved.Contains(row)) continue;
                int original = row.ParameterIndex;
                if (!copies.TryGetValue(original, out int target))
                {
                    var settings = Unity2021Parameters.Parse(inspection.Entries[original]);
                    settings.Groups.Single(g => g.Name == CameraGroup).Name = StereoBlitResult.FullscreenCameraBuffer;
                    settings.Bindings.Single(b => b.Name == CameraGroup && b.Kind == 1).Name = StereoBlitResult.FullscreenCameraBuffer;
                    if (keep.Contains(original))
                    {
                        target = entries.Count;
                        entries.Add(settings.Encode());
                    }
                    else
                    {
                        target = original;
                        entries[target] = settings.Encode();
                    }
                    copies.Add(original, target);
                }
                if (original != target) SetNumber(row.ParameterReference, target);
            }
            RequireLimit(entries.Count <= UnityProgramTable.MaximumOutputProgramCount, "Fullscreen camera table size");
            ShaderProgramLayout.Read(shader, 12, version).Write(entries);
            var check = Unity2021ShaderSchema.Inspect(shader);
            RequirePreserved(check.Entries.Count == entries.Count && check.Variants.Count == inspection.Variants.Count,
                "Packed fullscreen camera replay length mismatch");
            for (int index = 0; index < entries.Count; ++index)
                RequirePreserved(entries[index].SequenceEqual(check.Entries[index]), "Packed fullscreen camera entry mismatch");
            for (int index = 0; index < check.Variants.Count; ++index)
            {
                var before = inspection.Variants[index];
                var after = check.Variants[index];
                int target = moved.Contains(before) ? copies[before.ParameterIndex] : before.ParameterIndex;
                RequirePreserved(before.ProgramIndex == after.ProgramIndex && target == after.ParameterIndex,
                    "Packed scene camera changed another selector");
            }
            return true;
        }

        private static (Unity2021PlayerVariant Vertex, Unity2021PlayerVariant Pixel) CameraStages(
            AssetTypeValueField pass, Unity2021ShaderInspection info)
        {
            var selected = new HashSet<AssetTypeValueField>();
            foreach (string stage in new[] { "progVertex", "progFragment" })
                foreach (var bucket in Items(Field(pass, stage), "m_PlayerSubPrograms"))
                    foreach (var record in ShaderFields.Array(bucket).Children) selected.Add(record);
            Unity2021PlayerVariant vs = null, ps = null;
            foreach (var row in info.Variants)
            {
                if (!selected.Contains(row.Record)) continue;
                var program = info.Programs[row.ProgramIndex];
                if (!program.Keywords.Contains(Spi)) continue;
                if (!row.IsTierIndependent || program.Keywords.Length != 1 || program.LocalKeywords.Length != 0) return default;
                if (row.StageName == "progVertex" && vs == null) vs = row;
                else if (row.StageName == "progFragment" && ps == null) ps = row;
                else return default;
            }
            if (vs == null || ps == null) return default;
            // Move the pair atomically. Leaving a mixed stage on the quad's camera while
            // its partner reads scene matrices splits the draw across two camera spaces.
            if (!TryCameraUsage(vs, true, out bool vertex) || !TryCameraUsage(ps, false, out bool pixel)
                || !vertex && !pixel) return default;
            int spi = System.Array.IndexOf(info.KeywordNames, Spi);
            Require(spi >= 0 && info.KeywordFlags[spi] == 0, "Fullscreen stereo selector is not global");
            var names = ReadNames(pass);
            var link = D3D11Original2021Source.ValidateFullscreenCameraAliasLink(
                info.Programs[vs.ProgramIndex].Dxbc, Layout(vs, 1).Plan,
                info.Programs[ps.ProgramIndex].Dxbc, Layout(ps, 0).Plan);
            RequireProgram(link.RejectionKind, string.Join(" ", link.Diagnostics));
            return (vertex ? vs : null, pixel ? ps : null);

            Unity2021OriginalSourceLayout Layout(Unity2021PlayerVariant row, int stage)
            {
                var program = info.Programs[row.ProgramIndex];
                program.RequireMetadataModel();
                var layout = Unity2021OriginalSourceLayout.ReadWithSource(info.Parameters[row.ParameterIndex],
                    row.CommonParameters, names, stage, true, program.Dxbc);
                // An alias edits the variant only. A common descriptor would then have
                // no matching variant group, or would affect other selectors if renamed.
                foreach (var buffer in layout.Buffers)
                    Require(buffer.BindingName != CameraGroup || buffer.CommonByteSize == 0,
                        "Fullscreen camera shares its packed descriptor with other variants");
                return layout;
            }

            bool TryCameraUsage(Unity2021PlayerVariant row, bool vertexStage, out bool scene)
            {
                scene = false;
                var parameter = info.Parameters[row.ParameterIndex];
                var bank = parameter.Groups.FirstOrDefault(b => b.Name == CameraGroup);
                if (bank == null) return true;
                foreach (var field in bank.Parameters)
                {
                    if (field.Name == "unity_StereoMatrixVP" && vertexStage) continue;
                    if (!StereoBlitRule.IsSceneCameraField(field.Name)) return false;
                    scene = true;
                }
                return !scene || parameter.Bindings.Count(b => b.Name == CameraGroup && b.Kind == 1) == 1;
            }
        }
    }
}
