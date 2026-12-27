using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    // Optional rendering adaptation. Native simulation and source stream/module settings
    // stay untouched; only this owned camera-facing snapshot gains lighting attributes.
    internal sealed class PreviewGeneratedTrailLighting
    {
        private readonly ParticleSystemRenderer renderer;
        private readonly ParticleSystem particle;
        private readonly bool originalLighting;
        private readonly List<Vector3> normals = new List<Vector3>();
        private readonly List<Vector4> tangents = new List<Vector4>();
        private Mesh mesh;
        private bool retired;
        private int frame = -1, cameraId, bakeCount, vertexCount, zeroNormals, zeroTangents;
        private uint indexCount;
        internal PreviewGeneratedTrailLighting(ParticleSystemRenderer renderer, ParticleSystem particle)
        {
            this.renderer = renderer; this.particle = particle;
            originalLighting = particle.trails.generateLightingData;
            mesh = new Mesh { name = "Converted trail lighting snapshot", hideFlags = HideFlags.HideAndDontSave };
            mesh.MarkDynamic();
        }
        internal Mesh Mesh => mesh;
        internal bool IsReleased => retired && !mesh;
        internal bool HasGeometry => mesh && vertexCount != 0 && indexCount != 0;
        internal void Validate()
        {
            if (retired || !renderer || !particle || !mesh || particle.trails.generateLightingData != originalLighting)
                throw new NotSupportedException("The borrowed native trail lighting profile or owned snapshot changed; unregister before drawing.");
        }
        internal void Update(Camera camera)
        {
            Validate();
            if (frame == Time.frameCount && cameraId == camera.GetInstanceID()) return;
            // No transform flags: native snapshot coordinates remain in renderer space,
            // so DrawMesh uses the same current object transform as the source renderer.
            mesh.Clear(false);
            renderer.BakeTrailsMesh(mesh, camera, (ParticleSystemBakeMeshOptions)0);
            vertexCount = mesh.vertexCount; indexCount = 0; zeroNormals = zeroTangents = 0;
            if (vertexCount != 0)
            {
                if (mesh.subMeshCount != 1 || mesh.GetTopology(0) != MeshTopology.Triangles
                    || !mesh.HasVertexAttribute(VertexAttribute.Position) || !mesh.HasVertexAttribute(VertexAttribute.TexCoord0))
                    throw new NotSupportedException("Generated trail lighting requires the native triangle snapshot and original UV0; no geometry or UV data is invented.");
                indexCount = mesh.GetIndexCount(0);
                if (indexCount != 0)
                {
                    if (!originalLighting || !mesh.HasVertexAttribute(VertexAttribute.Normal)) mesh.RecalculateNormals();
                    mesh.RecalculateTangents();
                    mesh.GetNormals(normals); mesh.GetTangents(tangents);
                    if (normals.Count != vertexCount || tangents.Count != vertexCount)
                        throw new NotSupportedException("Generated trail lighting attributes do not cover the native vertices.");
                    for (int i = 0; i < vertexCount; i++)
                    {
                        if (!Finite(normals[i].x) || !Finite(normals[i].y) || !Finite(normals[i].z)
                            || !Finite(tangents[i].x) || !Finite(tangents[i].y) || !Finite(tangents[i].z) || !Finite(tangents[i].w))
                            throw new NotSupportedException("Generated trail lighting produced a non-finite attribute; no fallback basis is substituted.");
                        if (normals[i].sqrMagnitude == 0) zeroNormals++;
                        if (tangents[i].x == 0 && tangents[i].y == 0 && tangents[i].z == 0) zeroTangents++;
                    }
                }
            }
            frame = Time.frameCount; cameraId = camera.GetInstanceID(); bakeCount++;
        }
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static float[] BoundsWords(Bounds bounds) => new[]
            { bounds.center.x, bounds.center.y, bounds.center.z, bounds.size.x, bounds.size.y, bounds.size.z };
        private Bounds SubmissionBounds()
        {
            var local = mesh.bounds; var transform = renderer.localToWorldMatrix;
            var extent = local.extents;
            var x = transform.MultiplyVector(new Vector3(extent.x, 0, 0));
            var y = transform.MultiplyVector(new Vector3(0, extent.y, 0));
            var z = transform.MultiplyVector(new Vector3(0, 0, extent.z));
            return new Bounds(transform.MultiplyPoint3x4(local.center), 2 * new Vector3(
                Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
                Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
                Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z)));
        }
        internal void Retire()
        {
            if (retired) return;
            retired = true;
            if (mesh) Object.Destroy(mesh);
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["MeshId"] = mesh ? (object)mesh.GetInstanceID() : null, ["BakeCount"] = bakeCount,
            ["Frame"] = frame, ["CameraId"] = cameraId, ["VertexCount"] = vertexCount, ["IndexCount"] = indexCount,
            ["ZeroNormalCount"] = zeroNormals, ["ZeroTangentCount"] = zeroTangents,
            ["SnapshotLocalBounds"] = mesh ? BoundsWords(mesh.bounds) : null,
            ["SubmissionWorldBounds"] = mesh && renderer ? BoundsWords(SubmissionBounds()) : null,
            ["SourceRendererWorldBounds"] = renderer ? BoundsWords(renderer.bounds) : null,
            ["OriginalGenerateLightingData"] = originalLighting,
            ["Policy"] = "Opt-in private native trail snapshot; original vertices/triangles/UV/color retained, normals derived when native lighting generation is disabled, tangents derived from geometry/normal/UV0. Source emitter, simulation, streams and modules unchanged. Original authored lighting parity and per-eye native expansion are not claimed."
        };
    }
}
