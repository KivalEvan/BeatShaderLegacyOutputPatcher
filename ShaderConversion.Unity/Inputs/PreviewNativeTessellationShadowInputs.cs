using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    internal sealed class PreviewNativeTessellationShadowInputs : IPreviewNativeShadowRendererInputs
    {
        private sealed class Bank
        {
            internal Material Material;
            internal int LastFrame = -1, Uploads, SourceCrc;
            internal Matrix4x4 Object, Inverse, Projection, View;
            internal Vector4 Time, CameraPosition, ProjectionParameters, Bias;
        }
        private readonly PreviewRetainedMonoTessellationShadowCasterSelection selection;
        private readonly PreviewMonoShaderRuntime owner;
        private readonly MeshRenderer renderer;
        private readonly MeshFilter filter;
        private readonly Mesh mesh;
        private readonly int vertices, submeshes, layer;
        private readonly IndexFormat indexFormat;
        private readonly VertexAttributeDescriptor[] attributes;
        private readonly SubMeshDescriptor submesh;
        private readonly ShadowCastingMode casting;
        private readonly uint renderingLayers;
        private readonly bool sourcePassEnabled;
        private readonly bool sourceInstancing;
        private readonly string[] sourceKeywords;
        // Native URP owns all per-slice binding and raster work. Only one Material is needed.
        private readonly Bank[] banks = { new Bank() };
        private GameObject nativeCasterObject;
        private MeshRenderer nativeCaster;
        private bool nativeCasterEnabled;
        private bool retired, released;
        private int lastQueuedFrame = -1, lastExecutedFrame = -1, recordingValidations, submissionValidations, skippedFrames;
        private int lastLightId, lastLightIndex = -1, lastCascadeCount, lastAtlasWidth, lastAtlasHeight;
        private string lastSkipReason;
        private Rect[] lastViewports = Array.Empty<Rect>();
        public PreviewMonoShaderRegistration.Draw CameraDraw { get; }
        public bool IsReleased => released;
        public bool IsCurrent => !retired && lastExecutedFrame >= UnityEngine.Time.frameCount - 1;

        internal PreviewNativeTessellationShadowInputs(PreviewRetainedMonoTessellationShadowCasterSelection selection,
            PreviewMonoShaderRegistration.Draw draw, PreviewMonoShaderRuntime owner)
        {
            this.selection = selection; this.owner = owner; CameraDraw = draw;
            if (!selection.Receipt.UsesNativeBuiltInBindings)
                throw new NotSupportedException("Native tessellation shadows require the explicit original-built-in artifact mode.");
            if (selection.Metadata.Buffers.SelectMany(buffer => buffer.Fields).Any(field => field.Semantic == "_WorldSpaceLightPos0"))
                throw new NotSupportedException("This native tessellation route has no legacy directional-vector bridge.");
            renderer = draw.Renderer as MeshRenderer; mesh = draw.State.Mesh;
            if (!renderer || !mesh || draw.Bindings == null || !draw.Bindings.Contract.UsesTessellationGeometry)
                throw new NotSupportedException("Retained-MONO tessellation shadow needs its exact existing static five-stage camera draw.");
            filter = renderer.GetComponent<MeshFilter>();
            casting = renderer.shadowCastingMode; renderingLayers = renderer.renderingLayerMask; layer = renderer.gameObject.layer;
            if (casting == ShadowCastingMode.TwoSided)
                throw new NotSupportedException("Retained-MONO tessellation shadow has no qualified two-sided raster override.");
            vertices = mesh.vertexCount; submeshes = mesh.subMeshCount; indexFormat = mesh.indexFormat; attributes = mesh.GetVertexAttributes();
            if (draw.Submesh < 0 || draw.Submesh >= submeshes) throw new NotSupportedException("Retained-MONO tessellation shadow submesh is absent.");
            submesh = mesh.GetSubMesh(draw.Submesh);
            sourceKeywords = draw.Source.shaderKeywords.OrderBy(name => name, StringComparer.Ordinal).ToArray();
            sourceInstancing = draw.Source.enableInstancing;
            sourcePassEnabled = draw.Source.GetShaderPassEnabled(selection.SourceLightMode);
            Validate("owner");
        }

        internal void Initialize()
        {
            if (casting == ShadowCastingMode.Off || !sourcePassEnabled) return;
            // The registration owns this object before the first native allocation, including partial failure.
            foreach (var bank in banks)
            {
                bank.Material = new Material(selection.PrivateShader) { name = "Converted native tessellation shadow", hideFlags = HideFlags.HideAndDontSave };
            }
            PrepareNativeCaster();
        }

        private void PrepareNativeCaster()
        {
            if (mesh.subMeshCount != 1 || renderer.sharedMaterials.Length != 1 || CameraDraw.Submesh != 0 || CameraDraw.Slot != 0)
                throw new NotSupportedException("Native tessellation shadows require the complete original single-submesh/Material renderer.");
            var bank = banks[0];
            PrepareMaterial(bank);
            nativeCasterObject = new GameObject("Converted native ShadowCaster") { hideFlags = HideFlags.HideAndDontSave };
            nativeCasterObject.SetActive(false);
            nativeCasterObject.transform.SetParent(renderer.transform, false);
            nativeCasterObject.layer = layer;
            nativeCasterObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            nativeCaster = nativeCasterObject.AddComponent<MeshRenderer>();
            nativeCaster.sharedMaterials = new[] { bank.Material };
            nativeCasterEnabled = false;
            nativeCaster.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            nativeCaster.receiveShadows = renderer.receiveShadows;
            nativeCaster.renderingLayerMask = renderingLayers;
            nativeCaster.localBounds = renderer.localBounds;
            nativeCaster.enabled = false;
            nativeCasterObject.SetActive(true);
        }

        public bool NativeRenderingEnabled => nativeCasterEnabled && nativeCaster && nativeCaster.enabled;
        private string nativeEligibility = "WaitingForCamera";
        private bool cameraOpen;
        private int preparedFrame = -1;
        private Matrix4x4 preparedObject, preparedInverse;
        private Bounds preparedBounds, preparedLocalBounds;

        public void BeforeCameraCull(Camera camera)
        {
            CloseCamera();
            if (retired || !camera) return;
            if (!nativeCaster) { Skipped("AuthoredCastingOffOrPassDisabled"); return; }
            Validate("before-cull");
            PrepareMaterial(banks[0]);
            preparedObject = renderer.localToWorldMatrix; preparedInverse = renderer.worldToLocalMatrix;
            preparedBounds = renderer.bounds; preparedLocalBounds = renderer.localBounds; preparedFrame = UnityEngine.Time.frameCount;
            cameraOpen = true;
            nativeCasterEnabled = PreviewNativeShadowSceneEligibility.Allows(camera, layer, out nativeEligibility);
            nativeCaster.enabled = nativeCasterEnabled && renderer.enabled && renderer.gameObject.activeInHierarchy && !CameraDraw.State.OriginalForceOff;
            if (!nativeCaster.enabled) Skipped(nativeEligibility);
        }

        public void CloseCamera()
        { cameraOpen = false; nativeCasterEnabled = false; if (nativeCaster) nativeCaster.enabled = false; }

        public void Validate(string phase)
        {
            if (retired) throw new ObjectDisposedException(nameof(PreviewNativeTessellationShadowInputs));
            selection.ValidateOwners(); owner.ValidateTessellationDevice(geometryRasterizer: true);
            var draw = CameraDraw; var state = draw.State;
            PreviewMonoShaderRegistration.ValidateRetainedMonoTessellationShadowDraw(draw);
            if (!renderer || !filter || !mesh || filter.sharedMesh != mesh || state.Mesh != mesh
                || draw.Source != selection.CameraPasses.Source || !draw.Bindings.Copy || draw.Bindings.Copy.shader != selection.OriginalShader
                || !ReferenceEquals(draw.Bindings.Contract, selection.CameraPasses.Contracts[0])
                || mesh.vertexCount != vertices || mesh.subMeshCount != submeshes || mesh.indexFormat != indexFormat
                || !mesh.GetVertexAttributes().SequenceEqual(attributes) || !mesh.GetSubMesh(draw.Submesh).Equals(submesh)
                || renderer.shadowCastingMode != casting || renderer.renderingLayerMask != renderingLayers || renderer.gameObject.layer != layer
                || draw.Source.enableInstancing != sourceInstancing
                || !sourceKeywords.SequenceEqual(draw.Source.shaderKeywords.OrderBy(name => name, StringComparer.Ordinal))
                || draw.Source.GetShaderPassEnabled(selection.SourceLightMode) != sourcePassEnabled)
                throw new NotSupportedException("Retained-MONO tessellation shadow lost its exact camera draw, original Mesh schema, cast/mask/pass or selector ownership.");
            foreach (int channel in selection.Metadata.Channels)
            {
                VertexAttribute attribute;
                switch (channel)
                {
                    case 0: attribute = VertexAttribute.Position; break;
                    case 1: attribute = VertexAttribute.Normal; break;
                    case 2: attribute = VertexAttribute.Tangent; break;
                    case 3: attribute = VertexAttribute.Color; break;
                    case 4: attribute = VertexAttribute.TexCoord0; break;
                    case 5: attribute = VertexAttribute.TexCoord1; break;
                    case 6: attribute = VertexAttribute.TexCoord2; break;
                    case 7: attribute = VertexAttribute.TexCoord3; break;
                    default: throw new NotSupportedException("Retained-MONO tessellation shadow has an unsupported control-point channel " + channel + ".");
                }
                if (!mesh.HasVertexAttribute(attribute) && !selection.Metadata.UnconsumedChannels.ContainsKey(channel))
                    throw new NotSupportedException("Retained-MONO tessellation shadow is missing consumed original control-point channel " + attribute + ".");
            }
            foreach (var layout in selection.Metadata.Buffers)
                if (!draw.Source.GetConstantBuffer(layout.Name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Retained-MONO tessellation shadow cannot replace an original Material constant-buffer override: " + layout.Name + ".");
            foreach (var bank in banks.Where(bank => bank.Material))
            {
                if (bank.Material.shader != selection.PrivateShader)
                    throw new NotSupportedException("Retained-MONO tessellation shadow lost an owned Material's exact private Shader.");
                foreach (var layout in selection.Metadata.Buffers)
                    if (!bank.Material.GetConstantBuffer(layout.Name).Equals(default(GraphicsBufferHandle)))
                        throw new NotSupportedException("Native shadow owner acquired an explicit buffer override: " + layout.Name);
            }
            if (phase == "recording") recordingValidations++;
            if (phase == "submission") submissionValidations++;
        }

        public bool Casts(Camera camera, Light light, bool lightLayers)
            => cameraOpen && nativeCasterEnabled && casting != ShadowCastingMode.Off && sourcePassEnabled && renderer && renderer.enabled && renderer.gameObject.activeInHierarchy
                && !CameraDraw.State.OriginalForceOff && (camera.cullingMask & (1 << layer)) != 0
                && (light.cullingMask & (1 << layer)) != 0 && (!lightLayers || (unchecked((uint)light.renderingLayerMask) & renderingLayers) != 0);

        public void CollectBuffers(int cascade, List<GraphicsBuffer> buffers) { }

        private void PrepareMaterial(Bank bank)
        {
            bank.Material.CopyPropertiesFromMaterial(CameraDraw.Source);
            if (bank.Material.shader != selection.PrivateShader)
                throw new NotSupportedException("Retained-MONO tessellation submission lost its private Shader.");
            bank.Material.shaderKeywords = selection.SelectedKeywords;
            bank.Material.enableInstancing = false;
            bank.Material.SetShaderPassEnabled(selection.Receipt.NativeLightMode, sourcePassEnabled);
            ValidateNativeSelectors(bank.Material, false);
            bank.SourceCrc = CameraDraw.Source.ComputeCRC();
        }

        private void ValidateNativeSelectors(Material material, bool executing)
        {
            var local = new HashSet<string>(selection.LocalKeywords, StringComparer.Ordinal);
            var global = new HashSet<string>(selection.GlobalKeywords.Concat(new[] { SupportContract.Keyword }), StringComparer.Ordinal);
            foreach (string name in local.Concat(global))
            {
                var keyword = material.shader.keywordSpace.FindKeyword(name);
                if (!keyword.isValid || keyword.isOverridable == local.Contains(name)
                    || material.IsKeywordEnabled(keyword) != selection.SelectedKeywords.Contains(name, StringComparer.Ordinal))
                    throw new NotSupportedException("Retained-MONO tessellation shadow native keyword scope or selection differs: " + name + ".");
            }
            foreach (var keyword in material.shader.keywordSpace.keywords)
            {
                bool selected = selection.SelectedKeywords.Contains(keyword.name, StringComparer.Ordinal);
                if (!selected && material.IsKeywordEnabled(keyword))
                    throw new NotSupportedException("An unrelated native Material selector is enabled on the retained-MONO tessellation shadow: " + keyword.name + ".");
                bool service = global.Contains(keyword.name) || keyword.name == "STEREO_INSTANCING_ON" || keyword.name == "STEREO_MULTIVIEW_ON"
                    || keyword.name == "UNITY_SINGLE_PASS_STEREO" || keyword.name == "INSTANCING_ON"
                    || keyword.name == "PROCEDURAL_INSTANCING_ON" || keyword.name == "DOTS_INSTANCING_ON";
                if (executing && !selected && keyword.isOverridable && !local.Contains(keyword.name) && service && Shader.IsKeywordEnabled(keyword.name))
                    throw new NotSupportedException("A live global selector overrides the retained-MONO tessellation shadow: " + keyword.name + ".");
            }
            if (material.enableInstancing) throw new NotSupportedException("Retained-MONO tessellation shadow cannot use object instancing.");
        }

        public void Upload(UnsafeCommandBuffer command, Camera camera, VisibleLight visible, int lightIndex, ShadowSliceData slice,
            int cascade, int cascadeCount, int width, int height)
        {
            Validate("upload");
            if (!cameraOpen || preparedFrame != UnityEngine.Time.frameCount
                || !renderer.localToWorldMatrix.Equals(preparedObject) || !renderer.worldToLocalMatrix.Equals(preparedInverse)
                || !renderer.bounds.Equals(preparedBounds) || !renderer.localBounds.Equals(preparedLocalBounds))
                throw new NotSupportedException("Native tessellation owner changed after preparation before culling.");
            if (cascade < 0 || cascade >= cascadeCount || cascadeCount < 1 || cascadeCount > 4 || !nativeCaster || !nativeCasterEnabled
                || nativeCasterObject.transform.localToWorldMatrix != renderer.localToWorldMatrix
                || nativeCaster.worldToLocalMatrix != renderer.worldToLocalMatrix || nativeCaster.bounds != renderer.bounds
                || nativeCaster.GetComponent<MeshFilter>().sharedMesh != mesh || nativeCaster.sharedMaterial != banks[0].Material
                || nativeCaster.localBounds != renderer.localBounds || nativeCaster.shadowCastingMode != ShadowCastingMode.ShadowsOnly)
                throw new InvalidOperationException("Native cascade owner, original bounds, geometry, material or transform changed.");
            var bank = banks[0];
            if (!bank.Material) throw new NotSupportedException("The owned retained-MONO tessellation shadow Material expired.");
            if (bank.SourceCrc != CameraDraw.Source.ComputeCRC()) throw new InvalidOperationException("Authored material changed after native caster preparation.");
            ValidateNativeSelectors(bank.Material, true);
            var transform = renderer.localToWorldMatrix; var inverse = renderer.worldToLocalMatrix;
            var projection = GL.GetGPUProjectionMatrix(slice.projectionMatrix, true);
            if (!PreviewMonoBindings.Valid(transform) || !PreviewMonoBindings.Valid(inverse) || !PreviewMonoBindings.Valid(projection)
                || !PreviewMonoBindings.Valid(slice.viewMatrix) || slice.projectionMatrix.m33 != 1 || projection.m33 != 1
                || slice.projectionMatrix.m30 != 0 || slice.projectionMatrix.m31 != 0 || slice.projectionMatrix.m32 != 0)
                throw new NotSupportedException("Retained-MONO tessellation shadows require the actual finite orthographic slice and current object matrices.");
            // Preserve the existing current-input sign meaning using this light projection's actual GPU flip.
            var rawY = slice.projectionMatrix.GetRow(1); var gpuY = projection.GetRow(1);
            if (rawY.sqrMagnitude == 0 || gpuY != rawY && gpuY != -rawY)
                throw new NotSupportedException("Retained-MONO tessellation shadow cannot establish its actual projection-flip sign.");
            float sign = gpuY == rawY ? 1 : -1;
            float time = UnityEngine.Time.time; Vector3 position = camera.transform.position;
            bank.Time = new Vector4(time / 20, time, time * 2, time * 3);
            bank.CameraPosition = new Vector4(position.x, position.y, position.z, 0);
            bank.ProjectionParameters = new Vector4(sign, 0, 0, 0); // Y/Z/W are unread by the complete repaired-chain coverage proof.
            bank.Bias = new Vector4(0, 1, 0, 0);
            bank.Object = transform; bank.Inverse = inverse; bank.Projection = projection; bank.View = slice.viewMatrix;
            // Expected CPU values only: no buffer, matrix or Material setter runs here.
            // Unity's native draw owns actual per-slice binding; delivery remains unverified.
            lastQueuedFrame = UnityEngine.Time.frameCount;
            bank.LastFrame = UnityEngine.Time.frameCount; bank.Uploads++;
            lastLightId = visible.light.GetInstanceID(); lastLightIndex = lightIndex; lastCascadeCount = cascadeCount;
            lastAtlasWidth = width; lastAtlasHeight = height;
            if (lastViewports.Length != cascadeCount) lastViewports = new Rect[cascadeCount];
            lastViewports[cascade] = new Rect(slice.offsetX, slice.offsetY, slice.resolution, slice.resolution);
        }

        public void Submit(RasterCommandBuffer command, int cascade)
            => throw new InvalidOperationException("Native shadows use URP submissions.");
        public void Executed() { lastExecutedFrame = UnityEngine.Time.frameCount; lastSkipReason = null; }
        public void Skipped(string reason) { lastExecutedFrame = UnityEngine.Time.frameCount; lastSkipReason = reason; skippedFrames++; }
        public void Retire()
        {
            if (retired) return; CloseCamera(); retired = true;
            if (nativeCasterObject) { nativeCasterObject.SetActive(false); Object.Destroy(nativeCasterObject); }
            foreach (var bank in banks) if (bank.Material) Object.Destroy(bank.Material);
        }
        public bool TryRelease()
        {
            if (released) return true;
            if (!retired || UnityEngine.Time.frameCount <= lastQueuedFrame || banks.Any(bank => bank.Material)) return false;
            released = true; return true;
        }
        private static float[] MatrixValues(Matrix4x4 value) => Enumerable.Range(0, 16).Select(index => value[index]).ToArray();
        private static float[] VectorValues(Vector4 value) => new[] { value.x, value.y, value.z, value.w };
        public IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["SourceProof"] = selection.Receipt, ["SelectedPrograms"] = selection.Programs,
            ["PassIndex"] = selection.Receipt.PassIndex, ["NativePassIndex"] = selection.Receipt.PassIndex,
            ["SourceMaterialId"] = CameraDraw.Source ? CameraDraw.Source.GetInstanceID() : 0,
            ["PrivateShaderId"] = selection.PrivateShader ? selection.PrivateShader.GetInstanceID() : 0,
            ["RendererId"] = renderer ? renderer.GetInstanceID() : 0, ["MeshId"] = mesh ? mesh.GetInstanceID() : 0,
            ["MaterialSlot"] = CameraDraw.Slot, ["Submesh"] = CameraDraw.Submesh,
            ["VertexCount"] = vertices, ["IndexCount"] = submesh.indexCount, ["TrianglePatchCount"] = submesh.indexCount / 3,
            ["NativeDiagnosticEnabled"] = nativeCasterEnabled, ["NativeRouteStatus"] = nativeEligibility,
            ["NativeRouteEnabled"] = NativeRenderingEnabled,
            ["NativeDiagnosticRendererId"] = nativeCaster ? nativeCaster.GetInstanceID() : 0,
            ["NativeDiagnosticBoundsUnmodified"] = nativeCaster && nativeCaster.localBounds == renderer.localBounds,
            ["AuthoredCastMode"] = casting.ToString(), ["AuthoredLayer"] = layer, ["AuthoredRenderingLayerMask"] = renderingLayers,
            ["AuthoredPassEnabled"] = sourcePassEnabled, ["NativeLightMode"] = selection.Receipt.NativeLightMode,
            ["LastLightId"] = lastLightId, ["LastLightIndex"] = lastLightIndex, ["CascadeCount"] = lastCascadeCount,
            ["AtlasWidth"] = lastAtlasWidth, ["AtlasHeight"] = lastAtlasHeight,
            ["Viewports"] = lastViewports.Select(rect => new[] { rect.x, rect.y, rect.width, rect.height }).ToArray(),
            ["RecordingValidationCount"] = recordingValidations, ["SubmissionValidationCount"] = submissionValidations,
            ["LastQueuedFrame"] = lastQueuedFrame, ["LastExecutedFrame"] = lastExecutedFrame,
            ["SkippedFrameCount"] = skippedFrames, ["LastSkipReason"] = lastSkipReason,
            ["Banks"] = banks.Select((bank, index) => new { Slice = index, MaterialId = bank.Material ? bank.Material.GetInstanceID() : 0,
                bank.Uploads, bank.LastFrame, Object = MatrixValues(bank.Object), Inverse = MatrixValues(bank.Inverse),
                View = MatrixValues(bank.View), Projection = MatrixValues(bank.Projection), Time = VectorValues(bank.Time),
                CameraPosition = VectorValues(bank.CameraPosition), ProjectionParameters = VectorValues(bank.ProjectionParameters), Bias = VectorValues(bank.Bias),
                Buffers = Array.Empty<object>() }).ToArray(),
            ["NativeMaterialGroups"] = selection.Metadata.NativeMaterialGroups.ToArray(), ["ProjectionParamsXOnly"] = true,
            ["InputPolicy"] = "Native built-in metadata; no explicit constant buffers. Banks record CPU expectations only, not delivered values.",
            ["ExplicitConstantBufferCount"] = 0,
            ["AutomaticBindingDeliveryVerified"] = false,
            ["OriginalBufferWordsVerified"] = false, ["PhysicalNativeBindingsVerified"] = false, ["ObservedShadowPixelsVerified"] = false,
            ["NativePatchDeliveryVerified"] = false, ["TessellationWorkloadVerified"] = false, ["RuntimeAdmissionAllowed"] = false, ["Released"] = released
        };
    }

}
