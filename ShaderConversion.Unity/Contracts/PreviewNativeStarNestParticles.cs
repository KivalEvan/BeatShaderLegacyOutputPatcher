using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // This is the measured single-pass family. Cherry's original SPS multipass
    // mesh route and other native material-group profiles remain independent.
    internal static class PreviewNativeStarNestParticles
    {
        internal static bool HasLayout(PreviewMonoShaderContract contract)
        {
            if (contract == null || contract.NativeMaterialGlobals != PreviewMonoShaderContract.NativeMaterialGroup.StarNest240
                || contract.MaterialPassSelection == null || !PreviewMonoShaderContract.IsNativeStarNestMaterialGlobals(contract)
                || contract.OriginalSpsView || contract.Original2021DiagnosticView || contract.CurrentCameraViewport0Diagnostic
                || !contract.Channels.OrderBy(channel => channel).SequenceEqual(new[] { 0, 1, 4 })) return false;
            return PreviewNativeParticleProfiles.HasMatrixPrefix160(contract);
        }

        internal static void ValidateGeometry(ParticleSystemRenderer renderer, ParticleSystem particle)
        {
            if (!renderer || !particle || renderer.alignment != ParticleSystemRenderSpace.World
                || particle.main.simulationSpace != ParticleSystemSimulationSpace.Local || particle.main.scalingMode != ParticleSystemScalingMode.Local)
                throw new NotSupportedException("Native StarNest particles require the observed World alignment with original Local simulation and scaling.");
            bool meshBody = renderer.renderMode == ParticleSystemRenderMode.Mesh && !particle.trails.enabled;
            bool trailOnly = renderer.renderMode == ParticleSystemRenderMode.None && particle.trails.enabled;
            if (!meshBody && !trailOnly)
                throw new NotSupportedException("Native StarNest particles require their exact mesh-body or trail-only source module profile; no module is changed.");
            if (meshBody)
            {
                var mesh = renderer.mesh;
                if (renderer.meshCount != 1 || !mesh || mesh.subMeshCount != 1 || mesh.GetTopology(0) != MeshTopology.Triangles
                    || !mesh.HasVertexAttribute(VertexAttribute.Position) || !mesh.HasVertexAttribute(VertexAttribute.Normal)
                    || !mesh.HasVertexAttribute(VertexAttribute.TexCoord0))
                    throw new NotSupportedException("Native StarNest mesh particles require the original single triangle mesh with Position, Normal and UV0.");
            }
            var streams = new List<ParticleSystemVertexStream>();
            if (trailOnly) renderer.GetActiveTrailVertexStreams(streams); else renderer.GetActiveVertexStreams(streams);
            if (!streams.SequenceEqual(new[] { ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Normal, ParticleSystemVertexStream.Color, ParticleSystemVertexStream.UV }))
                throw new NotSupportedException("Native StarNest particle stream packing changed; no native stream or vertex channel is supplied.");
        }
    }
}
