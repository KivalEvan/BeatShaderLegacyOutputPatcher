using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        private Dictionary<Material, PreviewMaterialPassSet> pairedParticleCaptures;

        private bool TryGetPairedParticleCapture(Material material, out PreviewMaterialPassSet passes)
        {
            passes = null;
            if (CaptureLoadPlan == null || !material || !material.shader
                || !ShaderReports.TryGetValue(material.shader, out var report)) return false;
            if (pairedParticleCaptures?.TryGetValue(material, out passes) == true)
            {
                try
                {
                    passes.Contracts[0].MaterialPassSelection.Validate(material);
                    return true;
                }
                catch (NotSupportedException)
                {
                    pairedParticleCaptures.Remove(material);
                    passes = null;
                }
            }

            var identity = Prepared.Source.Shader(report);
            var lineage = CaptureLoadPlan.CaptureShaders.SingleOrDefault(shader => shader.MemberId == identity.MemberId
                && shader.ShaderPathId == identity.PathId);
            if (lineage == null || lineage.Omission != null || lineage.Contracts.Count != 1
                || lineage.Contracts[0].OriginalSpiCaptureSourceSha256 == null
                || lineage.Contracts[0].Capture?.RequiresPairedCamera != true
                || !Prepared.Source.NativeMaterialOwners(report).Any(owner => owner.Material.MemberId == identity.MemberId
                    && Get(owner.Material.MemberId, owner.Material.PathId) == material)) return false;

            // No selected stage in this exact source family can read array depth.
            // Reopening its serialized shader per live emitter would repeat cold preparation.
            if (namedCaptureOwners.TryGetValue(material, out var named)
                && named.Prepared.Shader.OriginalSpiCamera is OriginalSpiCaptureCameraAliasProof camera
                && ReferenceEquals(camera.Report, report) && camera.SourceShaderSha256 == lineage.Contracts[0].OriginalSpiCaptureSourceSha256
                && !camera.HasArrayDepthPrograms) return false;

            var archive = PreviewMaterialArtifactSnapshot.FromPreparedSource(Prepared.Source.Archive(report).NativeInput);
            var selection = archive.ReadCameraCaptureFamily(report).Resolve(material, id => Get(identity.MemberId, id));
            var selected = selection.Contracts[0];
            var capture = lineage.Contracts[0].Capture;
            if (selection.Contracts.Length != 1 || !selected.HasOriginalSpiPairedCaptureDepth
                || selected.Capture.CapturePassSha256 != capture.CapturePassSha256
                || selected.Capture.OrdinaryPassSha256 != capture.OrdinaryPassSha256
                || selected.PassIndex != capture.DerivativeOrdinaryPass) return false;

            using (var inheritance = new PreviewNativeVertexInputInheritance())
                passes = inheritance.Apply(archive.Bytes, selection);
            (pairedParticleCaptures ??= new Dictionary<Material, PreviewMaterialPassSet>()).Add(material, passes);
            return true;
        }
    }
}
