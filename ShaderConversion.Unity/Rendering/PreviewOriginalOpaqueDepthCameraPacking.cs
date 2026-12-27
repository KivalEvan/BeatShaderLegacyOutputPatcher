using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // Source-only draft. No project includes this file and no GPU resource or
    // pass is created. The caller must bind the original tuple eligibility,
    // serialized owner/slot and stored-input-absence proofs independently.
    internal sealed class PreviewOriginalOpaqueDepthCameraPacking
    {
        private readonly RuntimeNativeBufferPlan layout;
        private readonly PreviewRetainedMonoShadowBufferAlias alias;
        private readonly int register;

        private PreviewOriginalOpaqueDepthCameraPacking(OriginalSpsSourceBuffer source,
            Original2021Buffer declared)
        {
            layout = source.Layout; register = source.Register;
            if (source.ContainsAdaptedInt32Eye || register != declared.Register
                || layout.ByteSize != declared.Rows * 16 || declared.ElementStrideRows != 0
                || declared.PreserveOriginalView || layout.Members.Count == 0
                || layout.Members.Any(member => member.IsMaterialProperty))
                throw new NotSupportedException("Depth camera packing needs an exact non-material, bounded original native bank.");

            var occupancy = new int[declared.Rows];
            foreach (var member in layout.Members)
            {
                var field = member.Parameter;
                if (field.NumericType != UnityShaderNumericType.Float32 || field.ByteOffset < 0 || field.ByteOffset % 4 != 0)
                    throw new NotSupportedException("Depth camera packing has an unsupported typed field.");
                bool matrix = field.Semantic == "unity_StereoMatrixVP";
                bool position = field.Semantic == "unity_StereoWorldSpaceCameraPos";
                bool projection = field.Semantic == "_ProjectionParams";
                if (!(matrix && field.MatrixRows == 4 && field.ComponentCount == 4 && field.ArrayCount == 2
                    || position && field.MatrixRows == 0 && field.ComponentCount == 3 && field.ArrayCount == 2
                    || projection && field.MatrixRows == 0 && field.ComponentCount == 4 && field.ArrayCount == 0))
                    throw new NotSupportedException("No current-camera producer for the exact original field: " + field.Semantic);
                if (field.ByteOffset % 16 != 0)
                    throw new NotSupportedException("The understood original camera arrays require their serialized row alignment.");
                int elements = field.ArrayCount == 0 ? 1 : field.ArrayCount;
                int rows = matrix ? 4 : 1;
                int mask = (1 << field.ComponentCount) - 1;
                for (int element = 0; element < elements; element++)
                for (int row = 0; row < rows; row++)
                {
                    int at = field.ByteOffset / 16 + element * rows + row;
                    if (at < 0 || at >= occupancy.Length || (occupancy[at] & mask) != 0)
                        throw new NotSupportedException("Original depth camera fields overlap or leave the bank.");
                    occupancy[at] |= mask;
                }
            }
            // The existing complete original link proof bounds every actual
            // read to these metadata masks. This comparison admits no extra
            // unproduced field, padding lane or native-view preservation read.
            if (!occupancy.SequenceEqual(declared.ReadableMasks))
                throw new NotSupportedException("Depth camera providers do not cover the complete source-declared read domain.");
            alias = new PreviewRetainedMonoShadowBufferAlias(layout);
        }

        internal static PreviewOriginalOpaqueDepthCameraPacking Create(OriginalSpsSourceBuffer source,
            Original2021Buffer declared)
        {
            if (source == null || declared == null) throw new ArgumentNullException();
            return new PreviewOriginalOpaqueDepthCameraPacking(source, declared);
        }

        // Reuse the established alias identity; the future artifact must call
        // the existing checked envelope/metadata rewrite and fresh-name proof.
        // Only the appended bank name may change. This method does not rewrite.
        internal string PrivateBindingName => alias.BindingName;
        internal RuntimeNativeBufferPlan SourceLayout => layout;
        internal int SourceRegister => register;

        internal Snapshot Pack(UniversalCameraData camera, bool actualDepthTargetFlipped)
        {
            if (camera == null || !camera.camera || !camera.camera.isActiveAndEnabled
                || camera.renderType != CameraRenderType.Base || !camera.xr.enabled
                || !camera.xr.singlePassEnabled || camera.xr.viewCount != 2)
                throw new NotSupportedException("Original SPI depth camera packing needs the actual authorized two-eye base camera.");
            PinnedUrpContract.Validate();
            PinnedUrpContract.ValidateRenderer(camera.renderer, true, true);
            var views = new[] { camera.GetViewMatrix(0), camera.GetViewMatrix(1) };
            var projections = new[] { PinnedUrpContract.Projection(camera, actualDepthTargetFlipped, 0),
                PinnedUrpContract.Projection(camera, actualDepthTargetFlipped, 1) };
            if (views.Any(view => !PreviewMonoBindings.Valid(view))
                || projections.Any(projection => !PreviewMonoBindings.Valid(projection)) || views[0].Equals(views[1]))
                throw new NotSupportedException("Original depth camera packing lost finite distinct current eye views.");
            float near = camera.camera.nearClipPlane, far = camera.camera.farClipPlane;
            if (!Finite(near) || !Finite(far) || near <= 0 || far <= near)
                throw new NotSupportedException("Original depth projection parameters have no finite current clip range.");
            var inverseViews = views.Select(view => view.inverse).ToArray();
            var viewProjections = new[] { projections[0] * views[0], projections[1] * views[1] };
            var eyePositions = inverseViews.Select(inverse =>
            {
                Vector3 position = inverse.GetColumn(3);
                return new Vector4(position.x, position.y, position.z, 0);
            }).ToArray();
            var projectionParameters = new Vector4(actualDepthTargetFlipped ? -1 : 1, near, far, 1f / far);
            if (inverseViews.Any(inverse => !Finite(inverse)) || viewProjections.Any(vp => !Finite(vp))
                || eyePositions.Any(position => !Finite(position)) || !Finite(projectionParameters))
                throw new NotSupportedException("Original depth camera packing produced a non-finite inverse, VP, eye position or projection parameter.");
            var words = new Vector4[layout.ByteSize / 16];
            foreach (var member in layout.Members)
            {
                var field = member.Parameter;
                int first = field.ByteOffset / 16;
                if (field.Semantic == "_ProjectionParams")
                    words[first] = projectionParameters;
                else for (int eye = 0; eye < 2; eye++)
                {
                    if (field.Semantic == "unity_StereoMatrixVP")
                    {
                        for (int column = 0; column < 4; column++)
                            words[first + eye * 4 + column] = viewProjections[eye].GetColumn(column);
                    }
                    else
                    {
                        words[first + eye] = eyePositions[eye];
                    }
                }
            }
            // Zero-initialized lanes are outside the complete proved readable
            // domain. This is explicit current-camera input adaptation, never a
            // claim that historical native padding/source words were recovered.
            return new Snapshot(this, camera, actualDepthTargetFlipped, views, projections, inverseViews, near, far, words);
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector4 value) => Finite(value.x) && Finite(value.y) && Finite(value.z) && Finite(value.w);
        private static bool Finite(Matrix4x4 value)
        {
            for (int index = 0; index < 16; index++) if (!Finite(value[index])) return false;
            return true;
        }

        internal sealed class Snapshot
        {
            private readonly PreviewOriginalOpaqueDepthCameraPacking owner;
            private readonly UniversalCameraData camera;
            private readonly Camera nativeCamera;
            private readonly ScriptableRenderer renderer;
            private readonly Matrix4x4[] views, projections;
            private readonly bool flipped;
            private readonly float near, far;
            private readonly int frame;
            private readonly Vector4[] words;
            internal Snapshot(PreviewOriginalOpaqueDepthCameraPacking owner, UniversalCameraData camera, bool flipped,
                Matrix4x4[] views, Matrix4x4[] projections, Matrix4x4[] inverseViews, float near, float far, Vector4[] words)
            {
                this.owner = owner; this.camera = camera; this.flipped = flipped; this.views = views; this.projections = projections;
                this.near = near; this.far = far; this.words = words;
                InverseViews = Array.AsReadOnly((Matrix4x4[])inverseViews.Clone());
                nativeCamera = camera.camera; renderer = camera.renderer; frame = Time.frameCount;
            }
            // Copy for a future owned upload; caller cannot mutate retained words.
            internal void Validate(UniversalCameraData currentCamera, bool actualDepthTargetFlipped)
            {
                if (!ReferenceEquals(camera, currentCamera) || currentCamera.camera != nativeCamera
                    || currentCamera.renderer != renderer || frame != Time.frameCount || flipped != actualDepthTargetFlipped
                    || !nativeCamera || !nativeCamera.isActiveAndEnabled || nativeCamera.nearClipPlane != near
                    || nativeCamera.farClipPlane != far || !currentCamera.xr.enabled || !currentCamera.xr.singlePassEnabled
                    || currentCamera.xr.viewCount != 2)
                    throw new NotSupportedException("Depth camera packing lost its exact camera/frame/clip/eye ownership.");
                for (int eye = 0; eye < 2; eye++)
                    if (!views[eye].Equals(currentCamera.GetViewMatrix(eye))
                        || !projections[eye].Equals(PinnedUrpContract.Projection(currentCamera, flipped, eye)))
                        throw new NotSupportedException("Depth camera matrices changed after packing.");
                PinnedUrpContract.ValidateRenderer(currentCamera.renderer, true, true);
            }
            internal Vector4[] CopyWords(UniversalCameraData currentCamera, bool actualDepthTargetFlipped)
            { Validate(currentCamera, actualDepthTargetFlipped); return (Vector4[])words.Clone(); }
            internal IReadOnlyList<Matrix4x4> InverseViews { get; }
            internal string PrivateBindingName => owner.PrivateBindingName;
            internal int SourceRegister => owner.SourceRegister;
            internal bool HistoricalNativeBufferBitsRecovered => false;
            internal bool NativeDepthParticipationQualified => false;
            internal bool RuntimeAdmissionAllowed => false;
        }
    }
}
