using System;
using System.Linq;
using System.Collections.Generic;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            private const string VolumeBank = "LightVolumeUniforms", VolumeTexture = "_UdonLightVolume",
                VolumePoints = "_UdonPointLightVolumeTexture";

            // Only an explicitly absent optional producer may select the authored
            // disabled path. Use the paired capture proof for all dynamic addresses.
            private static void SelectDisabledVolume(Candidate item, Func<long, string> name,
                AssetTypeValueField v, UnityProgram vertex, AssetTypeValueField p, UnityProgram pixel,
                OriginalSpiPipelineSourceLayout fragment, Dictionary<uint, int> linkedEyes = null)
            {
                Require(!item.Instanced && !item.HasAuthoredInstancing && item.CaptureBinding != null &&
                    !Items(v, "m_ConstantBuffers").Any(b => name(Number(b, "m_NameIndex")) == VolumeBank) &&
                    !Items(v, "m_TextureParams").Any(t => StereoBlitResult.IsLightVolumeInput(name(Number(t, "m_NameIndex")))),
                    "A light volume requires an independent non-instanced fragment consumer");
                var bank = Buffer(fragment, VolumeBank);
                var enable = bank.Layout.Members.SingleOrDefault(m => m.Parameter.Semantic == "_UdonLightVolumeEnabled")?.Parameter;
                Require(enable != null && enable.NumericType == UnityShaderNumericType.Float32 &&
                    enable.ComponentCount == 1 && enable.MatrixRows == 0 && enable.ArrayCount == 0 && enable.ByteOffset == 0 &&
                    fragment.Plan.Buffers.Single(b => b.Register == bank.Register).Rows == 996,
                    "Unsupported optional light-volume layout");
                var volume = Texture(VolumeTexture, 3);
                var points = Texture(VolumePoints, 5);
                var capture = Texture(item.CaptureBinding, 5);
                var vs = OriginalSpiSourceLayout.Read(v, name, 1, true).Plan;
                var ps = OriginalSpiSourceLayout.Read(p, name, 0, true).Plan;
                Verify();
                pixel.Dxbc = D3D11OptionalVolume.Disable(pixel.Dxbc, fragment.Plan, bank.Register, volume.Register, points.Register);
                Verify(linkedEyes);

                OriginalSpsSourceTexture Texture(string binding, int dimension)
                {
                    var texture = fragment.Textures.SingleOrDefault(t => t.BindingName == binding);
                    Require(texture != null && texture.UnityDimension == dimension, "Invalid optional volume or scene-color texture");
                    return texture;
                }

                void Verify(Dictionary<uint, int> eyes = null)
                {
                    var proof = D3D11OriginalCaptureArrayContract.ValidateSceneColor(vertex.Dxbc, pixel.Dxbc, vs, ps,
                        capture.Register, capture.SamplerRegister, eyes);
                    RequireProgram(proof.RejectionKind, "Optional volume capture link: " + string.Join("; ", proof.Diagnostics));
                }
            }
        }
    }
}
