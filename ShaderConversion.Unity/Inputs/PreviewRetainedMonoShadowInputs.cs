using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    // Separate banks keep each queued slice's native Material and buffers stable through submission.
    // UnityPerMaterial always remains on that Material; no saved scalar/int value is marshalled by this route.
    internal sealed class PreviewRetainedMonoShadowInputs : IPreviewRetainedMonoShadowInputs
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
            internal int Uploads, Submissions, LastFrame = -1;
            internal Matrix4x4 Projection, View, Object, Inverse;
            internal Vector4 Bias, LightPosition, CameraPosition, Time;
        }
        private readonly PreviewRetainedMonoShadowCasterSelection selection;
        private readonly PreviewMonoShaderRegistration.Draw cameraDraw;
        private readonly MeshRenderer renderer;
        private readonly ShadowCastingMode casting;
        private readonly uint renderingLayers;
        private readonly int layer;
        private readonly Texture3D dither;
        private readonly PreviewNativePassProjection shadowPassProjection;
        // URP 17.3 supports at most four directional cascades; each queued slice owns separate resources.
        private readonly Bank[] banks = { new Bank(), new Bank(), new Bank(), new Bank() };
        private readonly Dictionary<string, Texture> uploadedTextures = new Dictionary<string, Texture>(StringComparer.Ordinal);
        private readonly string[] sourceKeywords, selectedKeywords, selectorNames;
        private readonly HashSet<string> localDomain;
        private readonly bool hasMaterialGroup, usesDither;
        private bool retired, released;
        private bool sourcePassEnabled, passStateCaptured;
        private string nativeLightMode;
        private int sourceCrc, lastQueuedFrame = -1, lastExecutedFrame = -1, recordingValidations, submissionValidations;
        private int skippedFrames;
        private string lastSkipReason;
        private int lastLightId, lastLightIndex = -1, lastCascadeCount, lastAtlasWidth, lastAtlasHeight, lastNativePass = -1;
        private Rect[] lastViewports = Array.Empty<Rect>();
        internal PreviewMonoShaderRegistration.Draw CameraDraw => cameraDraw;
        internal bool IsReleased => released;
        internal bool IsCurrent => !retired && lastExecutedFrame >= Time.frameCount - 1;

        internal PreviewRetainedMonoShadowInputs(PreviewRetainedMonoShadowCasterSelection selection, PreviewMonoShaderRegistration.Draw draw)
        {
            this.selection = selection; cameraDraw = draw; renderer = draw.Renderer as MeshRenderer;
            if (!renderer || draw.Bindings == null || !draw.State.ScopedSourceControlGeometry)
                throw new NotSupportedException("Retained-MONO shadow requires its existing exact source-control static camera owner.");
            casting = renderer.shadowCastingMode; renderingLayers = renderer.renderingLayerMask; layer = renderer.gameObject.layer;
            if (casting == ShadowCastingMode.TwoSided)
                throw new NotSupportedException("Retained-MONO shadow has no qualified two-sided raster-state override; the authored cast mode remains unchanged.");
            sourceKeywords = draw.Source.shaderKeywords;
            Array.Sort(sourceKeywords, StringComparer.Ordinal);
            var proof = selection.Metadata.Proof;
            selectedKeywords = proof.SelectedGlobalKeywords.Concat(proof.SelectedLocalKeywords)
                .Concat(selection.TexturePropertyOwner == null ? Array.Empty<string>() : new[] { SupportContract.Keyword }).ToArray();
            localDomain = new HashSet<string>(proof.LocalFeatureKeywords.Concat(proof.SelectedLocalKeywords), StringComparer.Ordinal);
            selectorNames = proof.GlobalFeatureKeywords.Concat(selectedKeywords).Concat(localDomain).Distinct(StringComparer.Ordinal).ToArray();
            hasMaterialGroup = selection.Metadata.Buffers.Any(buffer => buffer.Name == "UnityPerMaterial");
            usesDither = selection.Metadata.Textures.Any(texture => texture.BindingName == "_DitherMaskLOD");
            if (selection.TexturePropertyOwner != null)
            {
                selection.TexturePropertyOwner.Validate(draw.Source);
                shadowPassProjection = PreviewNativePassProjection.CreateMetadata(selection.TexturePropertyOwner.Shader, selection.CameraPasses.Contracts[0]);
            }
            if (usesDither) dither = PreviewNativeDitherMask.Borrow();
            Validate("owner");
            sourcePassEnabled = cameraDraw.Source.GetShaderPassEnabled(nativeLightMode); passStateCaptured = true;
        }

        internal void Initialize()
        {
            if (casting == ShadowCastingMode.Off || !sourcePassEnabled) return;
            // The registration owns this object before any native allocation, including partial failures.
            foreach (var bank in banks)
            {
                bank.Material = selection.TexturePropertyOwner == null ? new Material(cameraDraw.Source) : new Material(selection.TexturePropertyOwner.Shader);
                bank.Material.name = "Controlled retained-MONO shadow slice"; bank.Material.hideFlags = HideFlags.HideAndDontSave;
                foreach (var layout in selection.Metadata.Buffers.Where(buffer => buffer.Name != "UnityPerMaterial"))
                {
                    var buffer = new Buffer { Layout = layout, Words = new Vector4[layout.Bytes / 16], BindingNames = selection.TexturePropertyOwner == null
                        ? new[] { layout.Name } : PreviewMonoShaderContract.RetainedShadowBindingNames(selection.TexturePropertyOwner.Receipt.BufferAliases, layout) };
                    bank.Buffers.Add(buffer);
                    buffer.Gpu = new GraphicsBuffer(GraphicsBuffer.Target.Constant, buffer.Words.Length, 16);
                }
            }
        }

        internal void Validate(string phase)
        {
            var passes = selection.CameraPasses;
            if (retired || !renderer || !cameraDraw.Source || cameraDraw.Source != passes.Source
                || !cameraDraw.Bindings.Copy || cameraDraw.Source.shader != cameraDraw.Bindings.Copy.shader || !renderer.forceRenderingOff
                || renderer.shadowCastingMode != casting || renderer.renderingLayerMask != renderingLayers || renderer.gameObject.layer != layer
                || renderer.HasPropertyBlock() || !PreviewMonoShaderRuntime.SameShadowKeywords(sourceKeywords, cameraDraw.Source.shaderKeywords))
                throw new NotSupportedException("Retained-MONO shadow lost its source Material, original cast mode/masks, owned suppression or selector state.");
            foreach (var contract in passes.Contracts)
            {
                contract.MaterialPassSelection.Validate(passes.Source);
                contract.ValidateSourceControlGeometryOwner(passes.Source);
            }
            passes.Contracts[0].SourceControlGeometryMesh.Validate(renderer, cameraDraw.State.Mesh, cameraDraw.Slot, cameraDraw.Submesh, phase);
            lastNativePass = cameraDraw.Bindings.RetainedMonoShadowPass(selection.Metadata.Proof.PassIndex, out string mode);
            if (shadowPassProjection != null)
            {
                selection.TexturePropertyOwner.Validate(cameraDraw.Source);
                shadowPassProjection.Validate();
                lastNativePass = shadowPassProjection.NativePrimaryPass(selection.Metadata.Proof.PassIndex);
                if (lastNativePass < 0 || !string.Equals(shadowPassProjection.NativePrimaryMode(lastNativePass), mode, StringComparison.OrdinalIgnoreCase))
                    throw new NotSupportedException("The private retained-MONO Shader lost the exact original native ShadowCaster projection.");
                foreach (var bank in banks) if (bank.Material) selection.TexturePropertyOwner.Validate(cameraDraw.Source, bank.Material);
            }
            if (nativeLightMode != null && mode != nativeLightMode
                || passStateCaptured && cameraDraw.Source.GetShaderPassEnabled(mode) != sourcePassEnabled)
                throw new NotSupportedException("The exact retained-MONO native LightMode or authored pass-enable state changed.");
            nativeLightMode = mode;
            foreach (var layout in selection.Metadata.Buffers)
                if (!cameraDraw.Source.GetConstantBuffer(layout.Name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Retained-MONO shadow cannot replace an original Material constant-buffer override: " + layout.Name + ".");
            foreach (var bank in banks)
            {
                if (!bank.Material) continue;
                if (hasMaterialGroup
                    && !bank.Material.GetConstantBuffer("UnityPerMaterial").Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Retained-MONO shadow native Material group acquired a constant-buffer override.");
                foreach (var buffer in bank.Buffers)
                    foreach (string name in buffer.BindingNames)
                        if (!bank.Material.GetConstantBuffer(name).Equals(buffer.Handle))
                            throw new NotSupportedException("Retained-MONO shadow lost an authenticated owned constant-buffer binding: " + name + ".");
            }
            if (dither) PreviewNativeDitherMask.Validate(dither);
            else if (usesDither)
                throw new NotSupportedException("The borrowed native dither volume expired.");
            if (phase == "recording") recordingValidations++;
            if (phase == "submission") submissionValidations++;
        }

        internal bool Casts(Camera camera, Light light, bool lightLayers)
            => casting != ShadowCastingMode.Off && sourcePassEnabled && renderer && renderer.enabled && renderer.gameObject.activeInHierarchy
                && !cameraDraw.State.OriginalForceOff && (camera.cullingMask & (1 << layer)) != 0
                && (light.cullingMask & (1 << layer)) != 0 && (!lightLayers || (unchecked((uint)light.renderingLayerMask) & renderingLayers) != 0);

        // Borrow the exact bank resources for graph dependencies; this owner retains their deferred lifetime.
        internal void CollectBuffers(int cascade, List<GraphicsBuffer> buffers)
        {
            foreach (var buffer in banks[cascade].Buffers) buffers.Add(buffer.Gpu);
        }

        private void PrepareMaterial(Bank bank)
        {
            if (selection.TexturePropertyOwner == null) bank.Material.CopyPropertiesFromMaterial(cameraDraw.Source);
            else
            {
                // Copy the full source sheet before rebuilding the private texture declarations. Matching-only copying
                // omits authored saved properties absent from the Shader; copying on the private Shader loses its texture table.
                bank.Material.shader = selection.TexturePropertyOwner.SourceShader;
                try { bank.Material.CopyPropertiesFromMaterial(cameraDraw.Source); }
                finally { bank.Material.shader = selection.TexturePropertyOwner.Shader; }
                bank.Material.renderQueue = cameraDraw.Source.rawRenderQueue;
            }
            selection.TexturePropertyOwner?.PreservePassState(bank.Material, true);
            bank.Material.SetShaderPassEnabled(nativeLightMode, sourcePassEnabled);
            // Only the owned shadow Material selects retained MONO. The camera Material and source selectors stay borrowed.
            bank.Material.shaderKeywords = selectedKeywords;
            bank.Material.enableInstancing = false;
            ValidateNativeSelectors(bank);
            foreach (var texture in selection.Metadata.Textures)
            {
                string name = texture.BindingName;
                Texture value;
                if (name == "_DitherMaskLOD") { PreviewNativeDitherMask.Validate(dither); value = dither; bank.Material.SetTexture(name, value); }
                else if (selection.Metadata.AuthoredTextures.Contains(name)) value = cameraDraw.Source.GetTexture(name);
                else { value = Shader.GetGlobalTexture(name); bank.Material.SetTexture(name, value); }
                if (value && value.dimension != (TextureDimension)texture.UnityDimension)
                    throw new NotSupportedException("The retained-MONO native texture changed its declared resource dimension: " + name + ".");
                if (selection.TexturePropertyOwner != null && selection.TexturePropertyOwner.Receipt.TextureNames.Contains(name)
                    && (!bank.Material.HasProperty(name) || bank.Material.GetTexture(name) != value))
                    throw new NotSupportedException("The private retained-MONO Texture3D property did not retain its exact borrowed native resource: "
                        + name + "; HasProperty=" + bank.Material.HasProperty(name) + "; expectedTexture=" + (value ? value.GetInstanceID() : 0)
                        + "; actualTexture=" + (bank.Material.GetTexture(name) ? bank.Material.GetTexture(name).GetInstanceID() : 0) + ".");
                uploadedTextures[name] = value;
            }
            sourceCrc = cameraDraw.Source.ComputeCRC();
        }

        private void ValidateNativeSelectors(Bank bank)
        {
            var proof = selection.Metadata.Proof;
            foreach (string name in selectorNames)
            {
                var keyword = bank.Material.shader.keywordSpace.FindKeyword(name);
                bool expected = Array.IndexOf(selectedKeywords, name) >= 0;
                if (!keyword.isValid || keyword.isOverridable == localDomain.Contains(name) || bank.Material.IsKeywordEnabled(keyword) != expected)
                    throw new NotSupportedException("Retained-MONO native keyword scope or owned Material selection differs: " + name + ".");
            }
            foreach (var keyword in bank.Material.shader.keywordSpace.keywords)
            {
                bool enabled = Array.IndexOf(selectedKeywords, keyword.name) >= 0;
                if (!enabled && keyword.isOverridable && Shader.IsKeywordEnabled(keyword.name)
                    && (proof.GlobalFeatureKeywords.Contains(keyword.name) || keyword.name == SupportContract.Keyword
                        || keyword.name == "STEREO_INSTANCING_ON" || keyword.name == "STEREO_MULTIVIEW_ON" || keyword.name == "UNITY_SINGLE_PASS_STEREO"
                        || keyword.name == "INSTANCING_ON" || keyword.name == "PROCEDURAL_INSTANCING_ON" || keyword.name == "DOTS_INSTANCING_ON")
                    && !localDomain.Contains(keyword.name))
                    throw new NotSupportedException("A live global selector overrides the retained-MONO shadow cohort: " + keyword.name + ".");
            }
        }

        internal void Upload(UnsafeCommandBuffer command, Camera camera, VisibleLight visible, int lightIndex, ShadowSliceData slice,
            int cascade, int cascadeCount, int width, int height)
        {
            Validate("upload");
            var bank = banks[cascade];
            if (!bank.Material) throw new NotSupportedException("The owned retained-MONO shadow Material expired.");
            PrepareMaterial(bank);
            var transform = renderer.localToWorldMatrix; var inverse = renderer.worldToLocalMatrix;
            var projection = GL.GetGPUProjectionMatrix(slice.projectionMatrix, true);
            if (!PreviewMonoBindings.Valid(transform) || !PreviewMonoBindings.Valid(inverse) || !PreviewMonoBindings.Valid(projection)
                || !PreviewMonoBindings.Valid(slice.viewMatrix) || projection.m33 != 1)
                throw new NotSupportedException("Retained-MONO shadows require current finite object matrices and the actual orthographic GPU slice projection.");
            Vector3 position = camera.transform.position;
            Vector4 lightPosition = -visible.localToWorldMatrix.GetColumn(2); lightPosition.w = 0;
            float time = Time.time;
            bank.Time = new Vector4(time / 20, time, time * 2, time * 3);
            bank.CameraPosition = new Vector4(position.x, position.y, position.z, 0); bank.LightPosition = lightPosition;
            bank.Bias = new Vector4(0, 1, 0, 0); // Legacy near-plane clamp enabled for directional; target bias.z is a LightType, not this field.
            bank.Projection = projection; bank.View = slice.viewMatrix; bank.Object = transform; bank.Inverse = inverse;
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
                            case "glstate_matrix_projection": matrix = projection; break;
                            case "unity_MatrixVP": matrix = projection * slice.viewMatrix; break;
                            default: throw new NotSupportedException("Retained-MONO matrix provider is unavailable: " + field.Semantic);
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
                            case "_WorldSpaceLightPos0": value = bank.LightPosition; break;
                            case "unity_LightShadowBias": value = bank.Bias; break;
                            default: throw new NotSupportedException("Retained-MONO vector provider is unavailable: " + field.Semantic);
                        }
                        int word = field.ByteOffset / 16, first = field.ByteOffset % 16 / 4;
                        var packed = buffer.Words[word];
                        for (int component = 0; component < field.ComponentCount; component++) packed[first + component] = value[component];
                        buffer.Words[word] = packed;
                    }
                }
                // A queued upload still owns this resource if a later binding or draw fails.
                lastQueuedFrame = Time.frameCount;
                command.SetBufferData(buffer.Gpu, buffer.Words);
                foreach (string name in buffer.BindingNames)
                {
                    bank.Material.SetConstantBuffer(Shader.PropertyToID(name), buffer.Gpu, 0, buffer.Layout.Bytes);
                    buffer.Handle = bank.Material.GetConstantBuffer(name);
                    if (buffer.Handle.Equals(default(GraphicsBufferHandle)))
                        throw new NotSupportedException("Retained-MONO shadow did not retain its authenticated owned constant-buffer binding: " + name + ".");
                }
            }
            bank.LastFrame = Time.frameCount; bank.Uploads++;
            lastLightId = visible.light.GetInstanceID(); lastLightIndex = lightIndex; lastCascadeCount = cascadeCount;
            lastAtlasWidth = width; lastAtlasHeight = height;
            if (lastViewports.Length != cascadeCount) lastViewports = new Rect[cascadeCount];
            lastViewports[cascade] = new Rect(slice.offsetX, slice.offsetY, slice.resolution, slice.resolution);
        }

        internal void Submit(RasterCommandBuffer command, int cascade)
        {
            Validate("submission"); var bank = banks[cascade];
            ValidateNativeSelectors(bank);
            selection.TexturePropertyOwner?.PreservePassState(bank.Material, false);
            if (!sourcePassEnabled || !bank.Material.GetShaderPassEnabled(nativeLightMode)
                || bank.LastFrame != Time.frameCount || cameraDraw.Source.ComputeCRC() != sourceCrc
                || renderer.localToWorldMatrix != bank.Object || renderer.worldToLocalMatrix != bank.Inverse)
                throw new NotSupportedException("Retained-MONO shadow source inputs changed between upload and submission.");
            foreach (var texture in selection.Metadata.Textures)
            {
                string name = texture.BindingName;
                var current = name == "_DitherMaskLOD" ? dither : selection.Metadata.AuthoredTextures.Contains(name)
                    ? cameraDraw.Source.GetTexture(name) : Shader.GetGlobalTexture(name);
                if (current != uploadedTextures[name]) throw new NotSupportedException("Retained-MONO texture ownership changed before submission: " + name + ".");
                if (selection.TexturePropertyOwner != null && selection.TexturePropertyOwner.Receipt.TextureNames.Contains(name)
                    && bank.Material.GetTexture(name) != current)
                    throw new NotSupportedException("The private retained-MONO declared texture binding changed before submission: " + name + ".");
            }
            command.DrawMesh(cameraDraw.State.Mesh, bank.Object, bank.Material, cameraDraw.Submesh, lastNativePass);
            bank.Submissions++; lastQueuedFrame = Time.frameCount;
        }

        internal void Executed() { lastExecutedFrame = Time.frameCount; lastSkipReason = null; }
        internal void Skipped(string reason) { lastExecutedFrame = Time.frameCount; skippedFrames++; lastSkipReason = reason; }
        internal void Retire()
        {
            if (retired) return; retired = true;
            shadowPassProjection?.Dispose();
            foreach (var bank in banks) if (bank.Material) Object.Destroy(bank.Material);
        }
        internal bool TryRelease()
        {
            if (released) return true;
            if (!retired || Time.frameCount <= lastQueuedFrame || banks.Any(bank => bank.Material)) return false;
            foreach (var bank in banks) { foreach (var buffer in bank.Buffers) buffer.Gpu?.Dispose(); bank.Buffers.Clear(); }
            uploadedTextures.Clear(); released = true; return true;
        }
        // Detached diagnostics contain only primitive values; Unity's derived vector/matrix properties recurse during JSON serialization.
        private static float[] MatrixValues(Matrix4x4 value) => Enumerable.Range(0, 16).Select(index => value[index]).ToArray();
        private static float[] VectorValues(Vector4 value) => new[] { value.x, value.y, value.z, value.w };
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["PassIndex"] = selection.SourceProof.PassIndex, ["NativePassIndex"] = lastNativePass, ["SourceProof"] = selection.SourceProof,
            ["TexturePropertyReceipt"] = selection.TexturePropertyReceipt,
            ["PrivateTextureShaderId"] = selection.TexturePropertyOwner != null && selection.TexturePropertyOwner.Shader ? selection.TexturePropertyOwner.Shader.GetInstanceID() : 0,
            ["PrivateNativePassProjection"] = shadowPassProjection?.Diagnostics(),
            ["SourceMaterialId"] = cameraDraw.Source ? cameraDraw.Source.GetInstanceID() : 0,
            ["RendererId"] = renderer ? renderer.GetInstanceID() : 0, ["MaterialSlot"] = cameraDraw.Slot, ["Submesh"] = cameraDraw.Submesh,
            ["AuthoredCastMode"] = casting.ToString(), ["AuthoredLayer"] = layer, ["AuthoredRenderingLayerMask"] = renderingLayers,
            ["NativeLightMode"] = nativeLightMode, ["AuthoredPassEnabled"] = sourcePassEnabled,
            ["LastLightId"] = lastLightId, ["LastLightIndex"] = lastLightIndex, ["CascadeCount"] = lastCascadeCount,
            ["AtlasWidth"] = lastAtlasWidth, ["AtlasHeight"] = lastAtlasHeight, ["Viewports"] = lastViewports.Select(rect => new[] { rect.x, rect.y, rect.width, rect.height }).ToArray(),
            ["DitherTextureId"] = dither ? dither.GetInstanceID() : 0, ["RecordingValidationCount"] = recordingValidations,
            ["SubmissionValidationCount"] = submissionValidations, ["LastExecutedFrame"] = lastExecutedFrame, ["LastQueuedFrame"] = lastQueuedFrame,
            ["SkippedFrameCount"] = skippedFrames, ["LastSkipReason"] = lastSkipReason,
            ["Banks"] = banks.Select((bank, index) => new { Slice = index, MaterialId = bank.Material ? bank.Material.GetInstanceID() : 0,
                bank.Uploads, bank.Submissions, bank.LastFrame,
                Projection = MatrixValues(bank.Projection), View = MatrixValues(bank.View), Object = MatrixValues(bank.Object), Inverse = MatrixValues(bank.Inverse),
                Bias = VectorValues(bank.Bias), LightPosition = VectorValues(bank.LightPosition), CameraPosition = VectorValues(bank.CameraPosition), Time = VectorValues(bank.Time),
                Buffers = bank.Buffers.Select(buffer => new { buffer.Layout.Name, buffer.Layout.Bytes, buffer.Layout.Fields, buffer.BindingNames,
                    NativePropertyBindingObserved = !buffer.Handle.Equals(default(GraphicsBufferHandle)) }).ToArray() }).ToArray(),
            ["NativeMaterialGroup"] = "Complete Unity-owned typed UnityPerMaterial; no numeric coercion or replacement buffer",
            ["InputPolicy"] = "Current directional slice semantics; unprovided non-field words are diagnostic zeros",
            ["OriginalBufferWordsVerified"] = false, ["PhysicalNativeBindingsVerified"] = false, ["ObservedShadowPixelsVerified"] = false,
            ["RuntimeAdmissionAllowed"] = false, ["Released"] = released
        };

        PreviewMonoShaderRegistration.Draw IPreviewRetainedMonoShadowInputs.CameraDraw => CameraDraw;
        bool IPreviewRetainedMonoShadowInputs.IsReleased => IsReleased;
        bool IPreviewRetainedMonoShadowInputs.IsCurrent => IsCurrent;
        void IPreviewRetainedMonoShadowInputs.Validate(string phase) => Validate(phase);
        bool IPreviewRetainedMonoShadowInputs.Casts(Camera camera, Light light, bool lightLayers) => Casts(camera, light, lightLayers);
        void IPreviewRetainedMonoShadowInputs.CollectBuffers(int cascade, List<GraphicsBuffer> buffers) => CollectBuffers(cascade, buffers);
        void IPreviewRetainedMonoShadowInputs.Upload(UnsafeCommandBuffer command, Camera camera, VisibleLight visible, int lightIndex,
            ShadowSliceData slice, int cascade, int cascadeCount, int width, int height)
            => Upload(command, camera, visible, lightIndex, slice, cascade, cascadeCount, width, height);
        void IPreviewRetainedMonoShadowInputs.Submit(RasterCommandBuffer command, int cascade) => Submit(command, cascade);
        void IPreviewRetainedMonoShadowInputs.Executed() => Executed();
        void IPreviewRetainedMonoShadowInputs.Skipped(string reason) => Skipped(reason);
        void IPreviewRetainedMonoShadowInputs.Retire() => Retire();
        bool IPreviewRetainedMonoShadowInputs.TryRelease() => TryRelease();
        IReadOnlyDictionary<string, object> IPreviewRetainedMonoShadowInputs.Diagnostics() => Diagnostics();
    }
}
