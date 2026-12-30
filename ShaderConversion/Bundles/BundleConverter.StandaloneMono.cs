using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            // A vertex-only lighting axis need not have a fragment counterpart.
            // It must leave the executable and all other bindings unchanged.
            private static Dictionary<string, AssetTypeValueField> IndexStandaloneStages(Candidate candidate,
                ShaderProgramLayout layout, Func<long, string> name, string stage)
            {
                var rows = new Dictionary<string, AssetTypeValueField>(StringComparer.Ordinal);
                List<(AssetTypeValueField Row, string Plain)> lights = null;
                foreach (var row in layout.TargetRecords(candidate.Pass, stage))
                {
                    var global = Keywords("m_GlobalKeywordIndices");
                    if (global.Any(k => IsSupportedEngineColorSelector(k) &&
                        k != "DIRECTIONAL" && k != "LIGHTPROBE_SH" && k != StereoOnly[0] && k != VertexLightKeyword)) continue;
                    var local = Keywords("m_LocalKeywordIndices");
                    string key = AuthoredKey(global, local);
                    // HasEquivalentStereoTiers already checked both three-row groups.
                    if (!rows.ContainsKey(key)) rows.Add(key, row);
                    else if (!candidate.EquivalentTiers) rows[key] = null;
                    if (global.Contains(VertexLightKeyword))
                        (lights ??= new List<(AssetTypeValueField, string)>()).Add((row,
                            AuthoredKey(global.Where(k => k != VertexLightKeyword), local)));

                    string[] Keywords(string field) => Items(row, field).Select(k => name(Number(k)))
                        .OrderBy(k => k, StringComparer.Ordinal).ToArray();
                }
                if (lights != null)
                    foreach (var light in lights)
                    {
                        Require(rows.TryGetValue(light.Plain, out var plain) && plain != null, "Missing unlit selector for vertex lights");
                        int model = checked((int)Number(plain, "m_GpuProgramType"));
                        RequireLightSibling((plain, ReadProgram(candidate, layout, name, plain, model)),
                            (light.Row, ReadProgram(candidate, layout, name, light.Row, model)), name, true);
                    }
                return rows;
            }

            private void RequireStandaloneMonoLink(Candidate candidate, UnityProgram vertex, OriginalSpiPipelineStagePlan vs,
                UnityProgram pixel, OriginalSpiPipelineStagePlan ps, IReadOnlyList<OriginalSpsSourceTexture> textures,
                IReadOnlyList<OriginalSpsSourceTexture> paired, IReadOnlyList<OriginalSpsSourceSampler> inline = null)
            {
                var code = new[] { vertex.Dxbc, pixel.Dxbc };
                var plans = new[] { vs, ps };
                var link = D3D11OriginalSpiPipelineSource.ValidateOriginalSourceControlLink(code, plans, out var reports, out var control);
                if (sharedViewport && link.RejectionKind == ProgramRejectionKind.Unsupported)
                    link = D3D11OriginalSpiPipelineSource.ValidateOriginalSourceControlViewportLink(code, plans, out reports, out control, out _);
                RequireProgram(link.RejectionKind, "Standalone MONO stage link: " + string.Join("; ", link.Diagnostics));
                const uint vertexId = 6, instanceId = 8;
                Require(control.UniformExits.Count == 0 && reports[0].OriginalInputs.All(i =>
                    i.ConsumedMask == 0 || i.SystemValue != vertexId && i.SystemValue != instanceId),
                    "Standalone MONO requires a static draw without a hidden guard or vertex/instance index");
                if (candidate.CaptureBinding != null) CheckTexture(candidate.CaptureBinding);
                if (candidate.DepthCandidate) CheckTexture(OriginalSpiCaptureCameraAliasProof.DepthTexture);

                void CheckTexture(string binding)
                {
                    int count = paired.Count(t => t.BindingName == binding);
                    Require(count <= 1 && textures.Count(t => t.BindingName == binding) == count,
                        "MONO and SPI scene inputs differ");
                    if (count == 0) return;
                    var texture = textures.Single(t => t.BindingName == binding);
                    int sampler = texture.SamplerRegister;
                    Require(texture.UnityDimension == 2 && sampler >= 0 && sampler < 16 &&
                        textures.Count(t => t.SamplerRegister == sampler) == 1 && inline?.Any(s => s.Register == sampler) != true &&
                        D3D11TextureSamplerBindings.ReadPixelTextureSamplers(pixel.Dxbc, ps.Textures, ps.Samplers,
                            texture.Register).SequenceEqual(new[] { sampler }), "Unproved MONO scene texture or sampler");
                }
            }
        }
    }
}
