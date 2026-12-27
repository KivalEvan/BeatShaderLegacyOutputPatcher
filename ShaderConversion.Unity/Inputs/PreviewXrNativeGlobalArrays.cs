using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewXrNativeArrayMaterialOwner XrNativeArrayMaterialOwner;
        private bool xrNativeArrayInputBanksProved;

        /// <summary>Reads a separate static native-array family with complete source/program and retained-group binding proof.</summary>
        /// <param name="bytes">Verified converted artifact retaining every source program and exact report member.</param>
        /// <param name="report">Complete ordinary vertex/fragment conversion report for that exact Shader.</param>
        /// <returns>A selector family requiring exact native ownership and optional paired-view producer verification.</returns>
        /// <remarks>Resolve checks the selected canonical object and paired view banks, and proves the old singleton eye bank unread.
        /// No values, providers or resources are supplied. Static slot, override, current physical camera and producer checks remain
        /// mandatory at registration, recording and submission. The ordinary FPFC family is unchanged.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">Source/report, complete retained bindings or selected input-bank proof disagree.</exception>
        /// <exception cref="NotSupportedException">The source requires another pass, topology, object or camera-input service.</exception>
        public static PreviewMaterialPassFamily ReadXrNativeGlobalArrayMaterialFamily(byte[] bytes, ShaderConversionReport report)
            => ReadNativeMaterialGlobalsFamily(bytes, report, null, xrArrays: true);

        internal static bool IsXrNativeArrayStaticLayout(PreviewMonoShaderContract contract)
        {
            if (contract == null || !contract.RequiresNativeGlobalArrayProvider || !IsNativeTypedGlobals(contract)
                || !PreviewMonoBindings.NativeStaticPrefix(contract) || contract.PrimaryPassCount != 1 || contract.PassIndex != 0
                || contract.SerializedPassTypes == null || contract.SerializedPassTypes.Length != 1 || contract.SerializedPassTypes[0] != 0
                || contract.TriangleGeometryStage || contract.Tessellation != null || contract.Capture != null
                || contract.OriginalSpsView || contract.Original2021DiagnosticView || contract.RequiresSingleViewCamera
                || contract.RequiresCurrentCameraArrayDepth || contract.LegacyParticleArrayDepth
                || contract.NativeScheduling != null || contract.NativeVariantSelection != null || contract.ParticleRole != null
                || contract.NativeRendererPropertyBlocks) return false;
            foreach (var texture in contract.Textures)
                if (texture.Name == "_CameraDepthTexture") return false;
            Buffer views = null;
            foreach (var buffer in contract.Buffers)
            {
                if (buffer.DeferredOriginalInstancing || buffer.MergedDeclaredExtents) return false;
                if (buffer.Name != "UnityStereoViewBuffer") continue;
                if (views != null) return false;
                views = buffer;
            }
            if (views == null || views.Bytes != 1056 || views.Fields.Length == 0) return false;
            bool hasView = false, hasProjection = false, hasViewProjection = false;
            for (int index = 0; index < views.Fields.Length; index++)
            {
                var field = views.Fields[index];
                for (int previous = 0; previous < index; previous++)
                    if (views.Fields[previous].Name == field.Name) return false;
                if (field.Type != 0 || field.Count != 2 || field.ArraySize != 2 || field.RequiresUnreadProof) return false;
                if (field.Name == "unity_StereoWorldSpaceCameraPos")
                { if (field.Offset != 1024 || field.Rows != 0 || field.Components != 3) return false; continue; }
                int offset;
                switch (field.Name)
                {
                    case "unity_StereoMatrixP": offset = 0; hasProjection = true; break;
                    case "unity_StereoCameraInvProjection": offset = 128; break;
                    case "unity_StereoMatrixV": offset = 256; hasView = true; break;
                    case "unity_StereoMatrixInvV": offset = 384; break;
                    case "unity_StereoMatrixVP": offset = 512; hasViewProjection = true; break;
                    default: return false;
                }
                if (field.Offset != offset || field.Rows != 4 || field.Components != 4) return false;
            }
            if (!hasViewProjection && !(hasView && hasProjection)) return false;
            foreach (var buffer in contract.Buffers)
            {
                if (buffer.Name == "$Globals" || buffer.Name == "UnityPerDraw" || buffer == views) continue;
                if (buffer.Name == "UnityStereoEyeIndex")
                {
                    if (buffer.Bytes != 16 || buffer.Fields.Length != 1) return false;
                    var field = buffer.Fields[0];
                    if (field.Name != "unity_StereoEyeIndex" || field.Type != 1 || field.Offset != 0 || field.Rows != 0
                        || field.Components != 1 || field.Count != 1 || field.ArraySize != 0) return false;
                }
                else
                {
                    if (buffer.Name != "UnityReflectionProbes" || buffer.Bytes != 128) return false;
                    foreach (var field in buffer.Fields)
                        if (field.Type != 0 || field.Rows != 0 || field.Components != 4 || field.Count != 1 || field.ArraySize != 0
                            || !(field.Name == "unity_SpecCube0_HDR" && field.Offset == 48
                                || field.Name == "unity_SpecCube1_HDR" && field.Offset == 112)) return false;
                }
            }
            return true;
        }

        internal PreviewMonoShaderContract WithXrNativeGlobalArrayOwner(Shader shader, long pathId,
            Func<long, UnityEngine.Object> getMaterial)
        {
            if (!IsXrNativeArrayStaticLayout(this))
                throw new NotSupportedException("XR native arrays require the exact typed static prefix and paired camera banks.");
            var copy = WithNativeGlobalArrayOwner(shader, pathId, getMaterial);
            // Reuse the single owner already resolved into the association map. A second
            // lookup may return another Material; later observations must retain this reference.
            var original = copy.nativeMaterialOwners.Keys.Single();
            copy.XrNativeArrayMaterialOwner = new PreviewXrNativeArrayMaterialOwner(original, shader, pathId, getMaterial);
            copy.xrNativeArrayInputBanksProved = true;
            return copy;
        }

        internal bool HasXrNativeArrayRoute => xrNativeArrayInputBanksProved;

        internal bool HasXrNativeArrayProfile => xrNativeArrayInputBanksProved && XrNativeArrayMaterialOwner != null
            && IsXrNativeArrayStaticLayout(this);

        internal bool CanSupportXrNativeArrays(INativeShaderResources resources, out string reason)
        {
            if (!HasXrNativeArrayProfile)
            { reason = "XR native arrays require a source-proved static profile and affirmative view-invariant original producer capability."; return false; }
            return CanSupplyXrNativeArrays(resources, out reason);
        }

        internal bool CanSupplyXrNativeArrays(INativeShaderResources resources, out string reason)
        {
            reason = null;
            if (!(resources is IXrNativeGlobalArrayResources paired))
            { reason = "XR native arrays require a source-proved static profile and affirmative view-invariant original producer capability."; return false; }
            foreach (var requirement in NativeGlobalArrayRequirements)
                if (!paired.CanSupportXrArray(requirement, out reason)) return false;
            return true;
        }

        internal static void ProveXrNativeArrayInputBanks(byte[] bytes, ShaderConversionReport report,
            int[] selectedPasses, IReadOnlyDictionary<string, bool> states)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                Require(selectedPasses.Length == 1 && selectedPasses[0] == 0, "XR arrays require one exact ordinary source pass.");
                var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[0];
                bool legacy = UsesLegacyKeywordSchema(tree);
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                var layout = ShaderMetadataAccess.ReadLayout(tree, ReadSerializationSchema(tree).EntrySize, assets.file.Metadata.UnityVersion, true, false);
                var programs = layout.TargetPrograms.ToArray();
                var vertices = Selected("progVertex"); var fragments = Selected("progFragment");
                var pixels = fragments.Select(Program).ToArray();
                foreach (var record in vertices.Concat(fragments))
                {
                    var bindings = Items(record, "m_ConstantBufferBindings").Where(binding => Name(binding, names) == "UnityStereoEyeIndex").ToArray();
                    Require(bindings.Length <= 1, "XR array input bank has an ambiguous singleton-eye binding.");
                    if (bindings.Length == 0) continue;
                    int slot = Number(bindings[0], "m_Index");
                    bool read = false;
                    var proof = vertices.Contains(record)
                        ? D3D11ProgramRetargeter.ValidateUnobservableVertexField(Program(record), pixels, slot, 0, 16, out read)
                        : D3D11ProgramRetargeter.ValidateUnreadFragmentField(Program(record), slot, 0, 16);
                    Require(proof.Success && !read, "XR array input banks require the complete original singleton eye bank unread: "
                        + string.Join("; ", proof.Diagnostics));
                }
                return true;

                AssetTypeValueField[] Selected(string stage)
                {
                    var records = Items(Get(pass, stage), "m_SubPrograms").Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                        && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")
                        && !Keywords(record, names, legacy).Any(IsObjectInstancingSelector)).ToArray();
                    var domain = new HashSet<string>(records.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                    records = records.Where(record => states.All(state => !domain.Contains(state.Key)
                        || Keywords(record, names, legacy).Contains(state.Key) == state.Value)).ToArray();
                    Require(records.Length > 0 && records.Length <= 2048, "XR array input banks require complete selected SPI stages.");
                    return records;
                }
                byte[] Program(AssetTypeValueField record)
                {
                    int index = Number(record, "m_BlobIndex");
                    Require(index >= report.OriginalProgramCount && index < programs.Length, "XR array source record has no exact added program.");
                    return ShaderMetadataAccess.ParseProgram(programs[index]).Dxbc;
                }
            });
    }

    internal sealed class PreviewXrNativeArrayMaterialOwner
    {
        internal readonly Material Original;
        private readonly Shader shader;
        private readonly long pathId;
        private readonly Func<long, UnityEngine.Object> getMaterial;

        internal PreviewXrNativeArrayMaterialOwner(Material original, Shader shader, long pathId,
            Func<long, UnityEngine.Object> getMaterial)
        { Original = original; this.shader = shader; this.pathId = pathId; this.getMaterial = getMaterial; }

        internal void Validate()
        {
            if (!ReferenceEquals(getMaterial(pathId), Original) || !Original || !shader || Original.shader != shader)
                throw new System.IO.InvalidDataException("XR native array Material getter no longer returns its exact associated object reference.");
        }
    }

    internal sealed class PreviewXrNativeArrayCameraState
    {
        private readonly struct Recording
        {
            private readonly UniversalCameraData data;
            private readonly Camera camera;
            private readonly RenderTexture target;
            private readonly int frame, width, height;
            private readonly Rect cameraRect, cameraPixelRect, leftViewport, rightViewport;
            private readonly Matrix4x4 leftView, rightView, leftProjection, rightProjection;
            private readonly int leftSlice, rightSlice;

            internal Recording(UniversalCameraData data, int frame, int width, int height)
            {
                if (data == null || !data.camera || !XRSettings.enabled || !data.camera.stereoEnabled
                    || !data.xr.enabled || !data.xr.singlePassEnabled || data.xr.viewCount != 2)
                    throw new NotSupportedException("XR native array recording requires the live paired physical-camera route.");
                this.data = data; camera = data.camera; target = camera.targetTexture;
                this.frame = frame; this.width = width; this.height = height;
                cameraRect = camera.rect; cameraPixelRect = camera.pixelRect;
                leftView = data.GetViewMatrix(0); rightView = data.GetViewMatrix(1);
                leftProjection = data.GetProjectionMatrix(0); rightProjection = data.GetProjectionMatrix(1);
                leftViewport = data.xr.GetViewport(0); rightViewport = data.xr.GetViewport(1);
                leftSlice = data.xr.GetTextureArraySlice(0); rightSlice = data.xr.GetTextureArraySlice(1);
                Validate(data, frame);
            }

            internal int Frame => frame;

            internal void Validate(UniversalCameraData current, int recordedFrame)
            {
                var descriptor = current.cameraTargetDescriptor;
                var expectedViewport = new Rect(0, 0, width, height);
                if (!camera || !ReferenceEquals(data, current) || !ReferenceEquals(camera, current.camera)
                    || frame != recordedFrame || frame != Time.frameCount || !XRSettings.enabled || !camera.stereoEnabled
                    || !current.xr.enabled || !current.xr.singlePassEnabled || current.xr.viewCount != 2
                    || !PreviewMonoShaderRuntime.IsPairedNativeArrayTarget(current.xr.enabled, current.xr.singlePassEnabled,
                        current.xr.viewCount, descriptor.dimension, descriptor.volumeDepth,
                        current.xr.GetTextureArraySlice(0), current.xr.GetTextureArraySlice(1))
                    || width <= 1 || height <= 1 || descriptor.width != width || descriptor.height != height
                    || !ReferenceEquals(camera.targetTexture, target) || !camera.rect.Equals(cameraRect)
                    || !camera.pixelRect.Equals(cameraPixelRect) || !cameraRect.Equals(new Rect(0, 0, 1, 1))
                    || !leftViewport.Equals(expectedViewport) || !rightViewport.Equals(expectedViewport)
                    || !leftView.Equals(current.GetViewMatrix(0)) || !rightView.Equals(current.GetViewMatrix(1))
                    || !leftProjection.Equals(current.GetProjectionMatrix(0)) || !rightProjection.Equals(current.GetProjectionMatrix(1))
                    || !leftViewport.Equals(current.xr.GetViewport(0)) || !rightViewport.Equals(current.xr.GetViewport(1))
                    || leftSlice != current.xr.GetTextureArraySlice(0) || rightSlice != current.xr.GetTextureArraySlice(1))
                    throw new NotSupportedException("XR native array camera/frame, eye matrices, full viewports, target geometry or layers0/1 changed after recording.");
            }

            internal bool MatchesViews(Matrix4x4[] views)
                => views.Length == 2 && leftView.Equals(views[0]) && rightView.Equals(views[1]);
        }

        private Recording recording;
        private long execution;
        private bool uploaded, uploadedFlip;
        private Matrix4x4 uploadedLeftProjection, uploadedRightProjection;

        private PreviewXrNativeArrayCameraState() { }

        internal static void Record(ref PreviewXrNativeArrayCameraState state, UniversalCameraData data,
            int frame, long execution, int width, int height)
        {
            // Publish only after validation. A later graph recording invalidates the old upload receipt.
            var recording = new Recording(data, frame, width, height);
            state ??= new PreviewXrNativeArrayCameraState();
            state.recording = recording;
            state.execution = execution;
            state.uploaded = false;
        }

        internal bool MatchesExecution(long recordedExecution) => execution == recordedExecution;

        internal void Validate(UniversalCameraData current, int recordedFrame, long recordedExecution, bool requireUpload, bool flipped)
        {
            if (!MatchesExecution(recordedExecution))
                throw new NotSupportedException("XR native array camera witness belongs to a different graph execution.");
            recording.Validate(current, recordedFrame);
            if (requireUpload && !MatchesUploadedProjection(flipped,
                PinnedUrpContract.Projection(current, flipped, 0), PinnedUrpContract.Projection(current, flipped, 1)))
                throw new NotSupportedException("XR native array submission differs from its exact uploaded eye projections or target origin.");
        }

        private bool MatchesUploadedProjection(bool flipped, Matrix4x4 left, Matrix4x4 right)
            => uploaded && uploadedFlip == flipped && uploadedLeftProjection.Equals(left) && uploadedRightProjection.Equals(right);

        internal void ObserveUpload(UniversalCameraData current, long recordedExecution, bool flipped, Matrix4x4[] views, Matrix4x4[] projections)
        {
            Validate(current, recording.Frame, recordedExecution, false, false);
            if (!recording.MatchesViews(views) || projections.Length != 2
                || !projections[0].Equals(PinnedUrpContract.Projection(current, flipped, 0))
                || !projections[1].Equals(PinnedUrpContract.Projection(current, flipped, 1)))
                throw new NotSupportedException("XR native array upload did not use its exact recorded current-camera eye inputs.");
            uploadedLeftProjection = projections[0]; uploadedRightProjection = projections[1];
            uploadedFlip = flipped; uploaded = true;
        }
    }

    internal sealed partial class PreviewMonoBindings
    {
        internal PreviewXrNativeArrayCameraState XrNativeArrayCamera;
    }
}
