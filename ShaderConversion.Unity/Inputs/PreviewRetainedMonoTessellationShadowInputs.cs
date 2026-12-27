using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    internal sealed class PreviewRetainedMonoTessellationShadowInputs : IPreviewRetainedMonoShadowInputs
    {
        private sealed class Buffer
        {
            internal PreviewRetainedMonoShadowMetadata.Buffer Layout;
            internal GraphicsBuffer Gpu;
            internal GraphicsBufferHandle Handle;
            internal Vector4[] Words;
            internal string[] BindingNames;
        }
        private sealed class Bank
        {
            internal Material Material;
            internal readonly List<Buffer> Buffers = new List<Buffer>();
            internal int LastFrame = -1, Uploads, Submissions, SourceCrc;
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
        private readonly string[] sourceKeywords, selectorNames;
        private readonly HashSet<string> local, global;
        // URP 17.3 supports at most four directional cascades; each queued slice owns separate resources.
        private readonly Bank[] banks = { new Bank(), new Bank(), new Bank(), new Bank() };
        private bool retired, released;
        private int lastQueuedFrame = -1, lastExecutedFrame = -1, recordingValidations, submissionValidations, skippedFrames;
        private int lastLightId, lastLightIndex = -1, lastCascadeCount, lastAtlasWidth, lastAtlasHeight;
        private string lastSkipReason;
        private Rect[] lastViewports = Array.Empty<Rect>();
        public PreviewMonoShaderRegistration.Draw CameraDraw { get; }
        public bool IsReleased => released;
        public bool IsCurrent => !retired && lastExecutedFrame >= UnityEngine.Time.frameCount - 1;

        internal PreviewRetainedMonoTessellationShadowInputs(PreviewRetainedMonoTessellationShadowCasterSelection selection,
            PreviewMonoShaderRegistration.Draw draw, PreviewMonoShaderRuntime owner)
        {
            this.selection = selection; this.owner = owner; CameraDraw = draw;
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
            sourceKeywords = draw.Source.shaderKeywords;
            Array.Sort(sourceKeywords, StringComparer.Ordinal);
            local = new HashSet<string>(selection.LocalKeywords, StringComparer.Ordinal);
            global = new HashSet<string>(selection.GlobalKeywords.Concat(new[] { SupportContract.Keyword }), StringComparer.Ordinal);
            selectorNames = local.Concat(global).ToArray();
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
                bank.Material = new Material(selection.PrivateShader) { name = "Controlled retained-MONO tessellation shadow slice", hideFlags = HideFlags.HideAndDontSave };
                foreach (var layout in selection.Metadata.Buffers.Where(buffer => !selection.Metadata.NativeMaterialGroups.Contains(buffer.Name)))
                {
                    var buffer = new Buffer { Layout = layout, Words = new Vector4[layout.Bytes / 16], BindingNames = selection.Metadata.BindingNames[layout.Name] };
                    bank.Buffers.Add(buffer); buffer.Gpu = new GraphicsBuffer(GraphicsBuffer.Target.Constant, buffer.Words.Length, 16);
                }
            }
        }

        private bool MatchesAttributes()
        {
            if (mesh.vertexAttributeCount != attributes.Length) return false;
            for (int i = 0; i < attributes.Length; i++)
                if (!mesh.GetVertexAttribute(i).Equals(attributes[i])) return false;
            return true;
        }

        public void Validate(string phase)
        {
            if (retired) throw new ObjectDisposedException(nameof(PreviewRetainedMonoTessellationShadowInputs));
            selection.ValidateOwners(); owner.ValidateTessellationDevice(geometryRasterizer: true);
            var draw = CameraDraw; var state = draw.State;
            PreviewMonoShaderRegistration.ValidateRetainedMonoTessellationShadowDraw(draw);
            if (!renderer || !filter || !mesh || filter.sharedMesh != mesh || state.Mesh != mesh
                || draw.Source != selection.CameraPasses.Source || !draw.Bindings.Copy || draw.Bindings.Copy.shader != selection.OriginalShader
                || !ReferenceEquals(draw.Bindings.Contract, selection.CameraPasses.Contracts[0])
                || mesh.vertexCount != vertices || mesh.subMeshCount != submeshes || mesh.indexFormat != indexFormat
                || !MatchesAttributes() || !mesh.GetSubMesh(draw.Submesh).Equals(submesh)
                || renderer.shadowCastingMode != casting || renderer.renderingLayerMask != renderingLayers || renderer.gameObject.layer != layer
                || draw.Source.enableInstancing != sourceInstancing
                || !PreviewMonoShaderRuntime.SameShadowKeywords(sourceKeywords, draw.Source.shaderKeywords)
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
            foreach (var bank in banks)
            {
                if (!bank.Material) continue;
                if (bank.Material.shader != selection.PrivateShader)
                    throw new NotSupportedException("Retained-MONO tessellation shadow lost an owned Material's exact private Shader.");
                foreach (string group in selection.Metadata.NativeMaterialGroups)
                    if (!bank.Material.GetConstantBuffer(group).Equals(default(GraphicsBufferHandle)))
                        throw new NotSupportedException("Retained-MONO tessellation shadow native Material group acquired a constant-buffer override: " + group + ".");
                foreach (var buffer in bank.Buffers)
                    foreach (string name in buffer.BindingNames)
                        if (!bank.Material.GetConstantBuffer(name).Equals(buffer.Handle))
                            throw new NotSupportedException("Retained-MONO tessellation shadow lost an authenticated private constant-buffer binding: " + name + ".");
            }
            if (phase == "recording") recordingValidations++;
            if (phase == "submission") submissionValidations++;
        }

        public bool Casts(Camera camera, Light light, bool lightLayers)
            => casting != ShadowCastingMode.Off && sourcePassEnabled && renderer && renderer.enabled && renderer.gameObject.activeInHierarchy
                && !CameraDraw.State.OriginalForceOff && (camera.cullingMask & (1 << layer)) != 0
                && (light.cullingMask & (1 << layer)) != 0 && (!lightLayers || (unchecked((uint)light.renderingLayerMask) & renderingLayers) != 0);

        // Borrow the exact bank resources for graph dependencies; this owner retains their deferred lifetime.
        public void CollectBuffers(int cascade, List<GraphicsBuffer> buffers)
        {
            foreach (var buffer in banks[cascade].Buffers) buffers.Add(buffer.Gpu);
        }

        private void PrepareMaterial(Bank bank)
        {
            bank.Material.CopyPropertiesFromMaterial(CameraDraw.Source);
            if (bank.Material.shader != selection.PrivateShader)
                throw new NotSupportedException("Retained-MONO tessellation submission lost its private Shader.");
            bank.Material.shaderKeywords = selection.SelectedKeywords;
            bank.Material.enableInstancing = false;
            bank.Material.SetShaderPassEnabled(PreviewRetainedMonoTessellationShadowReceipt.PrivateLightMode, sourcePassEnabled);
            ValidateNativeSelectors(bank.Material);
            bank.SourceCrc = CameraDraw.Source.ComputeCRC();
        }

        private void ValidateNativeSelectors(Material material)
        {
            foreach (string name in selectorNames)
            {
                var keyword = material.shader.keywordSpace.FindKeyword(name);
                if (!keyword.isValid || keyword.isOverridable == local.Contains(name)
                    || material.IsKeywordEnabled(keyword) != (Array.IndexOf(selection.SelectedKeywords, name) >= 0))
                    throw new NotSupportedException("Retained-MONO tessellation shadow native keyword scope or selection differs: " + name + ".");
            }
            foreach (var keyword in material.shader.keywordSpace.keywords)
            {
                bool selected = Array.IndexOf(selection.SelectedKeywords, keyword.name) >= 0;
                if (!selected && material.IsKeywordEnabled(keyword))
                    throw new NotSupportedException("An unrelated native Material selector is enabled on the retained-MONO tessellation shadow: " + keyword.name + ".");
                bool service = global.Contains(keyword.name) || keyword.name == "STEREO_INSTANCING_ON" || keyword.name == "STEREO_MULTIVIEW_ON"
                    || keyword.name == "UNITY_SINGLE_PASS_STEREO" || keyword.name == "INSTANCING_ON"
                    || keyword.name == "PROCEDURAL_INSTANCING_ON" || keyword.name == "DOTS_INSTANCING_ON";
                if (!selected && keyword.isOverridable && !local.Contains(keyword.name) && service && Shader.IsKeywordEnabled(keyword.name))
                    throw new NotSupportedException("A live global selector overrides the retained-MONO tessellation shadow: " + keyword.name + ".");
            }
            if (material.enableInstancing) throw new NotSupportedException("Retained-MONO tessellation shadow cannot use object instancing.");
        }

        public void Upload(UnsafeCommandBuffer command, Camera camera, VisibleLight visible, int lightIndex, ShadowSliceData slice,
            int cascade, int cascadeCount, int width, int height)
        {
            Validate("upload");
            var bank = banks[cascade];
            if (!bank.Material) throw new NotSupportedException("The owned retained-MONO tessellation shadow Material expired.");
            PrepareMaterial(bank);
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
            foreach (var buffer in bank.Buffers)
            {
                Array.Clear(buffer.Words, 0, buffer.Words.Length);
                foreach (var field in buffer.Layout.Fields)
                {
                    if (field.MatrixRows != 0)
                    {
                        Matrix4x4 matrix;
                        switch (field.Semantic)
                        {
                            case "unity_ObjectToWorld": matrix = transform; break;
                            case "unity_WorldToObject": matrix = inverse; break;
                            case "unity_MatrixVP": matrix = projection * slice.viewMatrix; break;
                            case "glstate_matrix_projection": matrix = projection; break;
                            default: throw new NotSupportedException("Retained-MONO tessellation shadow matrix provider is unavailable: " + field.Semantic);
                        }
                        for (int column = 0; column < 4; column++) buffer.Words[field.ByteOffset / 16 + column] = matrix.GetColumn(column);
                    }
                    else
                    {
                        Vector4 value;
                        switch (field.Semantic)
                        {
                            case "_Time": value = bank.Time; break;
                            case "_WorldSpaceCameraPos": value = bank.CameraPosition; break;
                            case "_ProjectionParams": value = bank.ProjectionParameters; break;
                            case "unity_LightShadowBias": value = bank.Bias; break;
                            case "_WorldSpaceLightPos0": value = -visible.localToWorldMatrix.GetColumn(2); value.w = 0; break;
                            default: throw new NotSupportedException("Retained-MONO tessellation shadow vector provider is unavailable: " + field.Semantic);
                        }
                        int word = field.ByteOffset / 16, first = field.ByteOffset % 16 / 4; var packed = buffer.Words[word];
                        for (int component = 0; component < field.ComponentCount; component++) packed[first + component] = value[component];
                        buffer.Words[word] = packed;
                    }
                }
                // A queued upload still owns this resource if a later binding or draw fails.
                lastQueuedFrame = UnityEngine.Time.frameCount;
                command.SetBufferData(buffer.Gpu, buffer.Words);
                foreach (string name in buffer.BindingNames)
                {
                    bank.Material.SetConstantBuffer(Shader.PropertyToID(name), buffer.Gpu, 0, buffer.Layout.Bytes);
                    buffer.Handle = bank.Material.GetConstantBuffer(name);
                    if (buffer.Handle.Equals(default(GraphicsBufferHandle)))
                        throw new NotSupportedException("Retained-MONO tessellation shadow private constant-buffer binding was not retained: " + name + ".");
                }
            }
            bank.LastFrame = UnityEngine.Time.frameCount; bank.Uploads++;
            lastLightId = visible.light.GetInstanceID(); lastLightIndex = lightIndex; lastCascadeCount = cascadeCount;
            lastAtlasWidth = width; lastAtlasHeight = height;
            if (lastViewports.Length != cascadeCount) lastViewports = new Rect[cascadeCount];
            lastViewports[cascade] = new Rect(slice.offsetX, slice.offsetY, slice.resolution, slice.resolution);
        }

        public void Submit(RasterCommandBuffer command, int cascade)
        {
            Validate("submission"); var bank = banks[cascade]; ValidateNativeSelectors(bank.Material);
            if (bank.LastFrame != UnityEngine.Time.frameCount || CameraDraw.Source.ComputeCRC() != bank.SourceCrc
                || renderer.localToWorldMatrix != bank.Object || renderer.worldToLocalMatrix != bank.Inverse
                || bank.Material.shader != selection.PrivateShader
                || !bank.Material.GetShaderPassEnabled(PreviewRetainedMonoTessellationShadowReceipt.PrivateLightMode))
                throw new NotSupportedException("Retained-MONO tessellation shadow inputs or private pass changed after upload.");
            command.DrawMesh(mesh, bank.Object, bank.Material, CameraDraw.Submesh, selection.Receipt.PassIndex);
            bank.Submissions++; lastQueuedFrame = UnityEngine.Time.frameCount;
        }
        public void Executed() { lastExecutedFrame = UnityEngine.Time.frameCount; lastSkipReason = null; }
        public void Skipped(string reason) { lastExecutedFrame = UnityEngine.Time.frameCount; lastSkipReason = reason; skippedFrames++; }
        public void Retire()
        {
            if (retired) return; retired = true;
            foreach (var bank in banks) if (bank.Material) Object.Destroy(bank.Material);
        }
        public bool TryRelease()
        {
            if (released) return true;
            if (!retired || UnityEngine.Time.frameCount <= lastQueuedFrame || banks.Any(bank => bank.Material)) return false;
            foreach (var bank in banks) { foreach (var buffer in bank.Buffers) buffer.Gpu?.Dispose(); bank.Buffers.Clear(); }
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
            ["AuthoredCastMode"] = casting.ToString(), ["AuthoredLayer"] = layer, ["AuthoredRenderingLayerMask"] = renderingLayers,
            ["AuthoredPassEnabled"] = sourcePassEnabled, ["NativeLightMode"] = PreviewRetainedMonoTessellationShadowReceipt.PrivateLightMode,
            ["LastLightId"] = lastLightId, ["LastLightIndex"] = lastLightIndex, ["CascadeCount"] = lastCascadeCount,
            ["AtlasWidth"] = lastAtlasWidth, ["AtlasHeight"] = lastAtlasHeight,
            ["Viewports"] = lastViewports.Select(rect => new[] { rect.x, rect.y, rect.width, rect.height }).ToArray(),
            ["RecordingValidationCount"] = recordingValidations, ["SubmissionValidationCount"] = submissionValidations,
            ["LastQueuedFrame"] = lastQueuedFrame, ["LastExecutedFrame"] = lastExecutedFrame,
            ["SkippedFrameCount"] = skippedFrames, ["LastSkipReason"] = lastSkipReason,
            ["Banks"] = banks.Select((bank, index) => new { Slice = index, MaterialId = bank.Material ? bank.Material.GetInstanceID() : 0,
                bank.Uploads, bank.Submissions, bank.LastFrame, Object = MatrixValues(bank.Object), Inverse = MatrixValues(bank.Inverse),
                View = MatrixValues(bank.View), Projection = MatrixValues(bank.Projection), Time = VectorValues(bank.Time),
                CameraPosition = VectorValues(bank.CameraPosition), ProjectionParameters = VectorValues(bank.ProjectionParameters), Bias = VectorValues(bank.Bias),
                Buffers = bank.Buffers.Select(buffer => new { buffer.Layout.Name, buffer.Layout.Bytes, buffer.Layout.Fields, buffer.BindingNames }).ToArray() }).ToArray(),
            ["NativeMaterialGroups"] = selection.Metadata.NativeMaterialGroups.ToArray(), ["ProjectionParamsXOnly"] = true,
            ["InputPolicy"] = "Current directional slice semantics; complete authored groups remain Unity-owned; unprovided words are diagnostic zeros",
            ["OriginalBufferWordsVerified"] = false, ["PhysicalNativeBindingsVerified"] = false, ["ObservedShadowPixelsVerified"] = false,
            ["NativePatchDeliveryVerified"] = false, ["TessellationWorkloadVerified"] = false, ["RuntimeAdmissionAllowed"] = false, ["Released"] = released
        };
    }

    public sealed partial class PreviewMonoShaderRegistration
    {
        private static bool MaterialsMatch(List<Material> materials, Material[] expected)
        {
            if (materials.Count != expected.Length) return false;
            for (int i = 0; i < expected.Length; i++)
                if (!Equals(materials[i], expected[i])) return false;
            return true;
        }

        internal static void ValidateRetainedMonoTessellationShadowDraw(Draw draw)
        {
            var renderer = draw.Renderer as MeshRenderer; var state = draw.State; var mesh = state.Mesh;
            ValidateProfile(renderer, mesh);
            using var lease = ListPool<Material>.Get(out var materials);
            renderer.GetSharedMaterials(materials);
            if (!renderer.forceRenderingOff || state.Retained != null || state.StaticNativeCompanions
                || !MaterialsMatch(materials, state.Originals) || state.Originals.Length < mesh.subMeshCount
                || mesh.subMeshCount != state.OriginalSubmeshCount || draw.Slot < 0 || draw.Slot >= state.Originals.Length
                || state.Originals[draw.Slot] != draw.Source || draw.Submesh != Math.Min(draw.Slot, mesh.subMeshCount - 1)
                || draw.NativeStaticRenderer || draw.NativeNullableStatic || draw.NativeSkinned || draw.NativeParticleRole
                || mesh.GetTopology(draw.Submesh) != MeshTopology.Triangles || mesh.GetIndexCount(draw.Submesh) % 3 != 0)
                throw new NotSupportedException("Retained-MONO tessellation shadow lost its complete unchanged direct static triangle-patch camera ownership.");
        }
    }
}
