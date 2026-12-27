using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // Unity owns simulation, expansion, sorting and the original (possibly packed)
    // vertex streams. Publish only the certified camera material on its body slot.
    internal sealed class PreparedNamedParticleCapture
    {
        private readonly PreparedDrawingParticleBody body;
        private readonly Mesh[] meshes, current;
        private readonly ParticleSystemVertexStream[] streams;
        private readonly List<ParticleSystemVertexStream> active = new List<ParticleSystemVertexStream>();
        private readonly bool instanced, normal;
        private bool published;
        internal Mesh Primary => meshes.Length == 0 ? null : meshes[0];

        internal PreparedNamedParticleCapture(PreparedDrawingParticleBody body, PreviewMonoShaderContract contract)
        {
            this.body = body;
            var renderer = body.Renderer;
            bool mesh = renderer.renderMode == ParticleSystemRenderMode.Mesh;
            var shader = contract.PreparedNamedCaptureMaterial.Prepared.Shader;
            var camera = shader.OriginalSpiCamera;
            if (body.OriginalSlots.Length != 1 || contract.Capture?.Named != true || !contract.Capture.RequiresPairedCamera
                || camera == null || !ReferenceEquals(camera, shader.CurrentCameraClosure?.Proof.OriginalSpiSource)
                || !ReferenceEquals(camera.Report, contract.Report) || contract.TriangleGeometryStage
                || body.OriginalSlots[0].enableInstancing && contract.PreparedCaptureOrdinaryDispatch == null
                || (mesh ? renderer.meshCount < 1 : renderer.renderMode != ParticleSystemRenderMode.Billboard))
                throw new NotSupportedException("A named particle capture needs one verified ordinary stereo body slot.");
            if (contract.HasOriginalSpiPairedCaptureDepth || camera.HasArrayDepthPrograms
                && (contract.CapturePixelPrograms == null || camera.DepthPrograms(contract.CapturePixelPrograms, out _).Length != 0))
                throw new NotSupportedException("The selected particle pass needs separate camera-depth delivery.");

            renderer.GetActiveVertexStreams(active);
            if (!active.Contains(ParticleSystemVertexStream.Position))
                throw new NotSupportedException("Named particle capture needs the original position stream.");
            if (!mesh && !PreviewNativeVertexInputInheritance.SupportsCaptureBody(0, renderer.renderMode, body.System.trails.enabled, contract))
                throw new NotSupportedException("The selected particle pass cannot inherit the original billboard streams.");
            foreach (int channel in contract.Channels)
            {
                if (channel == 1) normal = true;
                // Mesh mode can change from a procedural to an ordinary layout.
                // Only position and normal have been verified across that change.
                if (mesh && channel != 0 && channel != 1
                    || channel == 1 && !active.Contains(ParticleSystemVertexStream.Normal)
                    || channel == 2 && !active.Contains(ParticleSystemVertexStream.Tangent)
                    || channel == 3 && !active.Contains(ParticleSystemVertexStream.Color))
                    throw new NotSupportedException("Named particle capture has no qualified original channel " + channel + ".");
            }
            streams = active.ToArray();
            instanced = renderer.enableGPUInstancing;
            meshes = mesh ? new Mesh[renderer.meshCount] : Array.Empty<Mesh>();
            current = mesh ? new Mesh[meshes.Length] : Array.Empty<Mesh>();
            if (mesh && renderer.GetMeshes(meshes) != meshes.Length)
                throw new NotSupportedException("Incomplete mesh particle input list.");
            Validate();
        }

        internal void Validate()
        {
            body.ValidateRole();
            var renderer = body.Renderer;
            PreviewMonoShaderRegistration.ValidateParticleCameraProfile(renderer, body.System, Primary, meshParticleCount: meshes.Length);
            if (renderer.enableGPUInstancing != (instanced && (!published || meshes.Length == 0))
                || meshes.Length != 0 && renderer.GetMeshes(current) != meshes.Length)
                throw new NotSupportedException("Named particle dispatch or the source mesh count changed.");
            for (int i = 0; i < meshes.Length; ++i)
            {
                var mesh = meshes[i];
                if (!mesh || current[i] != mesh || mesh.subMeshCount != 1 || mesh.vertexCount < 3 || mesh.lodCount > 1
                    || mesh.GetTopology(0) != MeshTopology.Triangles || !mesh.HasVertexAttribute(VertexAttribute.Position)
                    || normal && !mesh.HasVertexAttribute(VertexAttribute.Normal))
                    throw new NotSupportedException("Each particle input needs its original triangle mesh with the selected vertex channels.");
            }
            active.Clear();
            renderer.GetActiveVertexStreams(active);
            if (active.Count != streams.Length) throw new NotSupportedException("Named particle stream count changed.");
            for (int i = 0; i < streams.Length; ++i)
                if (active[i] != streams[i]) throw new NotSupportedException("Named particle stream layout changed.");
        }

        // Keep mesh draws out of the procedural variant. Billboard expansion
        // always stays on its original renderer with its author-provided flags.
        internal void Publish()
        {
            if (instanced && meshes.Length != 0) body.Renderer.enableGPUInstancing = false;
            published = true;
        }

        internal void Restore()
        {
            if (published && instanced && meshes.Length != 0 && body.Renderer) body.Renderer.enableGPUInstancing = true;
            published = false;
        }
    }
}
