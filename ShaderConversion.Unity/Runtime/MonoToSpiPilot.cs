using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    // One runtime, one borrowed renderer, one draw-local copy. No native GPU allocations or readbacks.
    internal sealed class MonoToSpiPilot : IDisposable
    {
        private static readonly string[] MaterialTags = { "RenderType", "Queue", "RenderPipeline", "LightMode", "DisableBatching", "ForceNoShadowCasting", "IgnoreProjector" };
        private static readonly Comparison<string> CompareKeywords = string.CompareOrdinal;
        private readonly VertexAttributeDescriptor[] currentAttributes = new VertexAttributeDescriptor[2];
        private readonly CompatibilityRuntime owner;
        private readonly List<ScriptableRenderContext> contexts = new List<ScriptableRenderContext>();
        private readonly List<Camera> cameras = new List<Camera>();
        private MeshRenderer renderer;
        private MeshFilter filter;
        private Mesh mesh;
        private Material original, copy;
        private Shader shader;
        private ShaderTagId forwardBaseTag;
        private ScriptableRenderer attachedRenderer;
        private LegacyShaderRendererFeature attachedFeature;
        private VertexAttributeDescriptor[] attributes;
        private int vertexCount, sourceCrc, copyCrc;
        private uint indexCount, indexStart, baseVertex;
        private IndexFormat indexFormat;
        private Texture[] textures;
        private bool addedBit, invalidSource, eligible, ready, scopeUncertain, disposed;
        private int graphCallbacks;
        private long generation, epoch, submittedEpoch = -1;
        private int lastSubmissionFrame = -1;
        private string error = "Attach and register the experimental profile before rendering.";
        private string sourceError;

        internal MonoToSpiPilot(CompatibilityRuntime owner)
        {
            this.owner = owner;
            RenderPipelineManager.beginContextRendering += BeginContext;
            RenderPipelineManager.endContextRendering += EndContext;
            RenderPipelineManager.beginCameraRendering += BeginCamera;
            RenderPipelineManager.endCameraRendering += EndCamera;
        }

        internal static void ValidateEnvironment()
        {
            if (Application.platform != RuntimePlatform.WindowsPlayer || Application.isEditor || Debug.isDebugBuild)
                throw new NotSupportedException("The experimental SPI pilot requires the pinned release Windows Player; Editor and development builds are excluded.");
            if (!SystemInfo.supportsRenderTargetArrayIndexFromVertexShader)
                throw new NotSupportedException("The experimental SPI pilot requires vertex-stage render-target array-index support.");
            MixedMaterialPartition.ValidatePipeline();
        }

        internal bool Registered => !ReferenceEquals(original, null);
        internal int BoundFrameCount { get; private set; }
        internal string Error { get { ObserveLive(); return error; } }
        internal bool IsReady { get { ObserveLive(); return ready && !invalidSource && owner.Status.FeatureCount == 1 && lastSubmissionFrame >= Time.frameCount - 1; } }
        internal string ServiceState { get { ObserveLive(); return !Registered ? "Unregistered" : invalidSource ? "SourceInvalidated" : IsReady ? "OwnedListScheduled" : "NotReady"; } }
        internal void RefreshReadiness() => ObserveLive();

        internal void CheckMutation()
        {
            if (contexts.Count != 0 || cameras.Count != 0 || graphCallbacks != 0 || scopeUncertain)
                throw new InvalidOperationException("Experimental SPI CPU scope is open or its closure is unknown (contexts=" + contexts.Count
                    + ", cameras=" + cameras.Count + ", graphCallbacks=" + graphCallbacks + ", uncertain=" + scopeUncertain
                    + "). Keep the registration and borrowed assets alive; dispose outside rendering callbacks after normal scope closure.");
        }

        internal void ValidateAttachment(ScriptableRenderer target, LegacyShaderRendererFeature owned)
        {
            CompatibilityRuntime.ValidateEnvironment(); ValidateEnvironment(); ValidateCamera(owner.TargetCamera);
            PinnedUrpContract.ValidateRenderer(target, false, true);
            var settings = owner.TargetCamera.GetComponent<UniversalAdditionalCameraData>();
            if (!settings || settings.scriptableRenderer != target) throw new NotSupportedException("Attach the pilot to the base camera's current UniversalRenderer.");
            var features = (List<ScriptableRendererFeature>)PinnedUrpContract.FeatureList.GetValue(target);
            const string message = "The experimental SPI renderer may contain only its owned installed feature; remove other features before attaching.";
            if (features == null) throw new NotSupportedException(message);
            foreach (var feature in features)
                if (feature && feature != owned) throw new NotSupportedException(message);
        }

        internal void FeatureChanged(ScriptableRenderer target, LegacyShaderRendererFeature feature)
        {
            generation++; Suspend("Feature attachment changed; a fresh qualified camera epoch is required.");
            attachedRenderer = target; attachedFeature = feature;
        }
        internal void InvalidateFeaturePasses() { generation++; Suspend("Feature passes changed; wait for a fresh qualified camera epoch."); }
        internal void PreCull(ScriptableRenderer target, Camera camera)
        {
            if (camera != owner.TargetCamera) return;
            ObserveLive();
            if (target != attachedRenderer) Suspend("The camera changed its renderer; reattach outside callbacks before another qualified epoch.");
        }

        internal void Register(Renderer[] candidates, BundleConversionResult result, IReadOnlyDictionary<Shader, ShaderConversionReport> mapping)
        {
            if (Registered) throw new InvalidOperationException("The experimental SPI runtime permits only one registration.");
            if (!attachedFeature || attachedRenderer == null) throw new InvalidOperationException("Attach the experimental SPI feature before registration.");
            if (candidates.Length != 1 || !(candidates[0] is MeshRenderer source)) throw new NotSupportedException("The pilot root must contain exactly one MeshRenderer; other renderer families and mixed roots are excluded.");
            var slots = source.sharedMaterials;
            if (slots.Length != 1 || !slots[0] || !slots[0].shader || mapping == null || mapping.Count != 1
                || !mapping.TryGetValue(slots[0].shader, out var report) || !ReferenceEquals(report, result.Shaders[0]))
                throw new ArgumentException("Map the root's sole actual native Shader to this result's sole converted report explicitly; names and uniform contracts are not identity.", nameof(mapping));
            var sourceFilter = source.GetComponent<MeshFilter>(); var sourceMesh = sourceFilter ? sourceFilter.sharedMesh : null;
            ValidateRenderer(source, sourceFilter, sourceMesh);
            ValidateShader(slots[0]);
            ValidateGlobalMarker(slots[0].shader);
            if ((source.renderingLayerMask & owner.ReservedRenderingLayerMask) != 0)
                throw new NotSupportedException("The pilot must add and own its exclusive routing bit; remove that bit from the source before registration.");
            ValidateAttachment(attachedRenderer, attachedFeature); ValidateVisibility(source);
            // Complete every admission check before allocating or modifying the renderer.
            var privateCopy = new Material(slots[0]) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                privateCopy.EnableKeyword(SupportContract.Keyword);
                renderer = source; filter = sourceFilter; mesh = sourceMesh; original = slots[0]; shader = original.shader; copy = privateCopy;
                forwardBaseTag = shader.FindPassTagValue(0, 0, new ShaderTagId("LightMode"));
                attributes = mesh.GetVertexAttributes(); vertexCount = mesh.vertexCount; indexCount = mesh.GetIndexCount(0); indexStart = mesh.GetIndexStart(0);
                baseVertex = mesh.GetBaseVertex(0); indexFormat = mesh.indexFormat;
                textures = Enumerable.Range(0, shader.GetPropertyCount()).Where(i => shader.GetPropertyType(i) == ShaderPropertyType.Texture)
                    .Select(i => original.GetTexture(shader.GetPropertyNameId(i))).ToArray();
                sourceCrc = original.ComputeCRC(); copyCrc = copy.ComputeCRC();
                ValidateMaterialCopy();
                addedBit = true; renderer.renderingLayerMask |= owner.ReservedRenderingLayerMask;
                generation++; invalidSource = false; sourceError = null; BoundFrameCount = 0; submittedEpoch = -1; lastSubmissionFrame = -1;
                Suspend("Awaiting a fresh qualified two-eye SPI camera epoch.");
            }
            catch { Unregister(); throw; }
        }

        private void ValidateRenderer(MeshRenderer source, MeshFilter sourceFilter, Mesh sourceMesh)
        {
            if (!source || !sourceFilter || !sourceMesh || sourceFilter.sharedMesh != sourceMesh || sourceMesh.subMeshCount != 1 || sourceMesh.lodCount > 1
                || sourceMesh.GetTopology(0) != MeshTopology.Triangles || source.isPartOfStaticBatch || source.gameObject.isStatic || source.staticShadowCaster
                || source.LODGroup || source.GetComponentInParent<LODGroup>() || source.GetComponentInParent<SortingGroup>()
                || source.sortingLayerID != 0 || source.sortingOrder != 0 || source.rendererPriority != 0
                || source.additionalVertexStreams || source.enlightenVertexStream || source.HasPropertyBlock()
                || source.lightmapIndex >= 0 || source.realtimeLightmapIndex >= 0 || source.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                throw new NotSupportedException("The pilot needs an unchanged non-static one-triangle-submesh MeshRenderer without batching, LOD/sorting groups, lightmaps, extra streams, property blocks or ShadowsOnly. Unregister and re-register after a source change.");
            ValidateMeshInputs(sourceMesh);
        }

        private void ValidateMeshInputs(Mesh sourceMesh)
        {
            // Metadata queries do not read vertex bytes or require a readable mesh. Run before copy allocation and on every live check.
            if (!sourceMesh.HasVertexAttribute(VertexAttribute.Position) || !sourceMesh.HasVertexAttribute(VertexAttribute.TexCoord0))
                throw new NotSupportedException("The pilot mesh must supply POSITION and UV0. Missing streams are not defaulted or invented.");
            bool exact = sourceMesh.vertexAttributeCount == currentAttributes.Length
                && sourceMesh.GetVertexAttributes(currentAttributes) == currentAttributes.Length;
            if (!MonoToSpiPilotContract.ValidateMeshLayout(exact ? currentAttributes : null, sourceMesh.vertexBufferCount,
                sourceMesh.GetVertexAttributeOffset(VertexAttribute.Position), sourceMesh.GetVertexAttributeOffset(VertexAttribute.TexCoord0),
                sourceMesh.GetVertexBufferStride(0), out var reason)) throw new NotSupportedException(reason);
        }

        private static string ValidateShader(Material material)
        {
            var native = material.shader;
            string mode;
            if (!native || !native.isSupported || native.subshaderCount != 1 || native.GetPassCountInSubshader(0) != 1 || material.passCount != 1
                || !string.Equals(mode = native.FindPassTagValue(0, 0, new ShaderTagId("LightMode")).name, "ForwardBase", StringComparison.OrdinalIgnoreCase)
                || !native.keywordSpace.FindKeyword(SupportContract.Keyword).isValid || !native.keywordSpace.FindKeyword("STEREO_INSTANCING_ON").isValid
                || material.IsKeywordEnabled(SupportContract.Keyword) || material.IsKeywordEnabled("STEREO_INSTANCING_ON") || material.enableInstancing
                || material.renderQueue < RenderQueueRange.opaque.lowerBound || material.renderQueue > RenderQueueRange.opaque.upperBound
                || !material.GetShaderPassEnabled(mode))
                throw new NotSupportedException("The explicit native Shader must be supported, single ForwardBase(0/0), with the two added keywords and an unmarked, non-instanced opaque original material and enabled authored pass.");
            return mode;
        }

        private static void ValidateGlobalMarker(Shader native)
        {
            if (native.keywordSpace.FindKeyword(SupportContract.Keyword).isOverridable && Shader.IsKeywordEnabled(SupportContract.Keyword))
                throw new NotSupportedException("The compatibility marker is globally enabled and can override the resident original material. Disable it externally and wait for a fresh epoch; the adapter never changes global keywords.");
        }

        private void ValidateMaterialCopy()
        {
            if (!original || !copy || original.shader != shader || copy.shader != shader || original.ComputeCRC() != sourceCrc || copy.ComputeCRC() != copyCrc)
                throw new NotSupportedException("The borrowed material or private copy changed. Unregister and re-register the verified source; no stale copy will be drawn.");
            var mode = ValidateShader(original);
            if (!copy.IsKeywordEnabled(SupportContract.Keyword) || copy.enableInstancing != original.enableInstancing || copy.renderQueue != original.renderQueue
                || copy.globalIlluminationFlags != original.globalIlluminationFlags || copy.doubleSidedGI != original.doubleSidedGI
                || !KeywordsMatch(original.shaderKeywords, copy.shaderKeywords))
                throw new NotSupportedException("The draw-local copy differs from the original beyond the compatibility marker. Unregister and re-register.");
            foreach (var tag in MaterialTags)
                if (original.GetTag(tag, false, "") != copy.GetTag(tag, false, "")) throw new NotSupportedException("Material render-state tag changed; unregister and re-register.");
            if (copy.GetShaderPassEnabled(mode) != original.GetShaderPassEnabled(mode)) throw new NotSupportedException("Material pass-enable state changed; unregister and re-register.");
            int textureIndex = 0;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                int id = shader.GetPropertyNameId(i); bool equal;
                switch (shader.GetPropertyType(i))
                {
                    case ShaderPropertyType.Color: equal = original.GetColor(id).Equals(copy.GetColor(id)); break;
                    case ShaderPropertyType.Vector: equal = original.GetVector(id).Equals(copy.GetVector(id)); break;
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range: equal = original.GetFloat(id).Equals(copy.GetFloat(id)); break;
                    case ShaderPropertyType.Int: equal = original.GetInteger(id) == copy.GetInteger(id); break;
                    case ShaderPropertyType.Texture:
                        var texture = textures[textureIndex++];
                        equal = (ReferenceEquals(texture, null) || texture) && original.GetTexture(id) == texture && copy.GetTexture(id) == texture
                            && original.GetTextureOffset(id).Equals(copy.GetTextureOffset(id)) && original.GetTextureScale(id).Equals(copy.GetTextureScale(id)); break;
                    default: equal = false; break;
                }
                if (!equal) throw new NotSupportedException("Material property or texture identity changed; unregister and re-register. Property ID " + id + ".");
            }
        }

        private static bool KeywordsMatch(string[] expected, string[] actual)
        {
            // Material returns fresh keyword arrays. Sorting these snapshots never mutates the materials.
            Array.Sort(expected, CompareKeywords);
            Array.Sort(actual, CompareKeywords);
            int expectedIndex = 0;
            for (int i = 0; i < actual.Length; i++)
            {
                if (actual[i] == SupportContract.Keyword) continue;
                if (expectedIndex >= expected.Length || !string.Equals(actual[i], expected[expectedIndex], StringComparison.Ordinal)) return false;
                expectedIndex++;
            }
            return expectedIndex == expected.Length;
        }

        private void ValidateSource()
        {
            ValidateRenderer(renderer, filter, mesh);
            using var lease = UnityEngine.Pool.ListPool<Material>.Get(out var materials);
            renderer.GetSharedMaterials(materials);
            if (materials.Count != 1 || materials[0] != original || (renderer.renderingLayerMask & owner.ReservedRenderingLayerMask) == 0
                || mesh.vertexCount != vertexCount || mesh.indexFormat != indexFormat || mesh.GetIndexCount(0) != indexCount || mesh.GetIndexStart(0) != indexStart
                || mesh.GetBaseVertex(0) != baseVertex || !currentAttributes[0].Equals(attributes[0])
                || !currentAttributes[1].Equals(attributes[1]))
                throw new NotSupportedException("Borrowed renderer/material/mesh layout or routing-bit ownership changed. The replacement array is preserved; unregister and re-register.");
            ValidateMaterialCopy();
        }

        private static void ValidateCamera(Camera camera)
        {
            var settings = camera ? camera.GetComponent<UniversalAdditionalCameraData>() : null;
            if (!camera || !camera.isActiveAndEnabled || camera.cameraType != CameraType.Game || !settings || settings.renderType != CameraRenderType.Base
                || (settings.cameraStack != null && settings.cameraStack.Count != 0))
                throw new NotSupportedException("The experimental SPI pilot requires an active Game base camera without an overlay stack.");
        }

        private void ValidateVisibility(MeshRenderer source)
        {
            foreach (Camera other in Resources.FindObjectsOfTypeAll(typeof(Camera)))
                if (other && other != owner.TargetCamera && other.gameObject.scene.IsValid() && other.isActiveAndEnabled
                    && (other.cullingMask & (1 << source.gameObject.layer)) != 0)
                    throw new NotSupportedException("A foreign active camera can see the pilot renderer's GameObject layer. Restrict visibility externally; the adapter never changes cameras or masks.");
        }

        private void ObserveLive()
        {
            if (!Registered || invalidSource || disposed) return;
            if (scopeUncertain) { Suspend("CPU scope closure is unknown; retain ownership and borrowed assets. Inspect the open-scope diagnostics before cleanup."); return; }
            try { ValidateSource(); }
            catch (Exception failure) { InvalidateSource(failure.Message); return; }
            try
            {
                ValidateGlobalMarker(shader);
                ValidateAttachment(attachedRenderer, attachedFeature); ValidateVisibility(renderer);
                owner.ValidatePilotReservation();
                if (!renderer.enabled || !renderer.gameObject.activeInHierarchy || renderer.forceRenderingOff)
                    throw new NotSupportedException("The pilot renderer is inactive or forceRenderingOff; re-enable externally and wait for a fresh camera epoch.");
                if ((owner.TargetCamera.cullingMask & (1 << renderer.gameObject.layer)) == 0)
                    throw new NotSupportedException("The attached camera no longer sees the renderer's layer; restore visibility and wait for a fresh epoch.");
                if (!attachedFeature || !attachedFeature.isActive || owner.Status.FeatureCount != 1)
                    throw new NotSupportedException("The owned feature is absent or inactive; reattach outside rendering callbacks.");
                var installed = (List<ScriptableRendererFeature>)PinnedUrpContract.FeatureList.GetValue(attachedRenderer);
                if (!installed.Contains(attachedFeature)) throw new NotSupportedException("The owned feature was removed from the current renderer; reattach outside rendering callbacks.");
                if (ready && !owner.TargetCamera.stereoEnabled) throw new NotSupportedException("The camera is no longer stereo; a fresh two-eye SPI epoch is required.");
                if (ready && lastSubmissionFrame < Time.frameCount - 1) throw new NotSupportedException("No current pilot camera epoch was serviced; wait for a fresh qualified SPI render.");
            }
            catch (Exception failure) { Suspend(failure.Message); }
        }

        internal bool TryAuthorize(LegacyShaderRendererFeature feature, UniversalCameraData camera, RenderGraph graph, TextureHandle color, TextureHandle depth,
            long expectedGeneration, long expectedEpoch)
        {
            if (expectedGeneration != generation || expectedEpoch != epoch || !Registered || invalidSource || !eligible) return false;
            ObserveLive();
            if (!eligible || invalidSource) return false;
            try
            {
                if (scopeUncertain || contexts.Count != 1 || cameras.Count != 1 || cameras[0] != owner.TargetCamera || camera.camera != owner.TargetCamera
                    || feature != attachedFeature || camera.renderer != attachedRenderer || camera.renderType != CameraRenderType.Base)
                    throw new NotSupportedException("No matching non-nested pilot camera/context epoch. Hook-bypassing render paths are not authorized.");
                PinnedUrpContract.ValidateRenderer(camera.renderer, true, true);
                if (!camera.xr.enabled || !camera.xr.singlePassEnabled || camera.xr.viewCount != 2
                    || camera.cameraTargetDescriptor.dimension != TextureDimension.Tex2DArray || camera.cameraTargetDescriptor.volumeDepth != 2)
                    throw new NotSupportedException("The pilot needs actual XR single pass, two views and a two-slice Texture2DArray target; no MONO or multipass fallback.");
                ValidateAttachmentTexture(graph, color); ValidateAttachmentTexture(graph, depth);
                var colorInfo = graph.GetRenderTargetInfo(color); var depthInfo = graph.GetRenderTargetInfo(depth);
                if (colorInfo.width != depthInfo.width || colorInfo.height != depthInfo.height || colorInfo.msaaSamples != depthInfo.msaaSamples)
                    throw new NotSupportedException("Active SPI color/depth attachments do not match in size and sample count.");
                return true;
            }
            catch (Exception failure) { Suspend(failure.Message); return false; }
        }

        private static void ValidateAttachmentTexture(RenderGraph graph, TextureHandle handle)
        {
            if (!handle.IsValid()) throw new NotSupportedException("The active SPI color/depth attachment is unavailable.");
            var descriptor = graph.GetTextureDesc(handle); var info = graph.GetRenderTargetInfo(handle);
            if (descriptor.dimension != TextureDimension.Tex2DArray || info.volumeDepth != 2 || info.width <= 1 || info.height <= 1 || info.msaaSamples < 1)
                throw new NotSupportedException("The active attachment must be a real two-slice Texture2DArray, not dummy/2D/double-wide storage.");
        }

        internal long Generation => generation;
        internal long Epoch => epoch;
        // The caller must authorize this generation immediately before accessing the copy.
        internal Material DrawLocalCopy => copy;
        internal ShaderTagId ForwardBaseTag => forwardBaseTag;
        internal void EnterGraphCallback() { graphCallbacks++; }
        internal void ExitGraphCallback() { graphCallbacks--; }
        internal void Queued()
        {
            submittedEpoch = epoch; lastSubmissionFrame = Time.frameCount; BoundFrameCount++;
            error = null; owner.Status.ForwardBaseRendererListSubmissions++;
        }
        internal void Fail(Exception failure) => Suspend(failure.Message);
        private void Suspend(string reason) { eligible = false; ready = false; error = invalidSource && sourceError != null ? sourceError : reason; owner.Status.LastError = error; owner.Status.LastSuccessfulFrame = -1; }
        private void InvalidateSource(string reason)
        {
            generation++; invalidSource = true;
            sourceError = "Pilot source invalidated: " + reason + " Unregister and re-register the verified source before any further owned draw.";
            Suspend(sourceError);
        }

        private void BeginContext(ScriptableRenderContext context, List<Camera> ignored)
        {
            contexts.Add(context);
            if (contexts.Count != 1) Suspend("Nested render contexts are not authorized for the pilot; wait for a fresh non-nested epoch.");
        }
        private void EndContext(ScriptableRenderContext context, List<Camera> ignored)
        {
            if (contexts.Count == 0 || !contexts[contexts.Count - 1].Equals(context) || cameras.Count != 0 || graphCallbacks != 0)
            { scopeUncertain = true; Suspend("CPU render-context closure did not match the open scopes; keep all borrowed assets and the copy alive."); return; }
            contexts.RemoveAt(contexts.Count - 1);
        }
        private void BeginCamera(ScriptableRenderContext context, Camera camera)
        {
            cameras.Add(camera);
            if (camera != owner.TargetCamera)
            {
                if (cameras.Count > 1 || (renderer && camera && (camera.cullingMask & (1 << renderer.gameObject.layer)) != 0))
                    Suspend("A foreign or nested camera entered the pilot visibility scope; wait for a fresh exclusive epoch.");
                return;
            }
            epoch++; ready = false; eligible = !invalidSource && Registered && !scopeUncertain && contexts.Count == 1 && cameras.Count == 1 && contexts[0].Equals(context);
            error = invalidSource && sourceError != null ? sourceError : eligible ? "Awaiting this camera epoch's SPI validation and owned list execution." : "A matching non-nested CPU context is required before pilot recording.";
            owner.Status.LastError = error;
            owner.Status.LastSuccessfulFrame = -1;
            ObserveLive();
        }
        private void EndCamera(ScriptableRenderContext context, Camera camera)
        {
            if (cameras.Count == 0 || cameras[cameras.Count - 1] != camera || contexts.Count == 0 || !contexts[contexts.Count - 1].Equals(context))
            { scopeUncertain = true; Suspend("CPU camera closure did not match its open scope; retain ownership and borrowed assets."); return; }
            if (camera == owner.TargetCamera)
            {
                ready = eligible && submittedEpoch == epoch && !invalidSource;
                if (ready) { owner.Status.FrameCount++; owner.Status.LastSuccessfulFrame = Time.frameCount; owner.Status.LastError = null; }
                else if (eligible) Suspend("No owned renderer list executed in this epoch; wait for a fresh qualified SPI render.");
                eligible = false;
            }
            cameras.RemoveAt(cameras.Count - 1);
        }

        internal IReadOnlyDictionary<string, object> Capture()
        {
            ObserveLive();
            return new Dictionary<string, object>
            {
                ["ExperimentalProfile"] = MonoToSpiRuntimeProfile.ExperimentalOriginalMono2019_3Sm4ForwardBaseSpi.ToString(),
                ["NativeQualified"] = false, ["Generation"] = generation, ["CameraEpoch"] = epoch, ["QueuedEpoch"] = submittedEpoch,
                ["LastSubmissionFrame"] = lastSubmissionFrame, ["OpenContexts"] = contexts.Count, ["OpenCameras"] = cameras.Count,
                ["GraphCallbacks"] = graphCallbacks, ["ScopeClosureUnknown"] = scopeUncertain, ["SourceInvalidated"] = invalidSource,
                ["IsReady"] = IsReady, ["Error"] = Error, ["BoundFrameCount"] = BoundFrameCount, ["CopyAssignedByAdapter"] = false
            };
        }

        internal void Unregister()
        {
            CheckMutation(); generation++; invalidSource = true; sourceError = "Registration cleanup invalidated future draws. Keep borrowed assets until disposal succeeds."; Suspend(sourceError);
            if (renderer && addedBit) renderer.renderingLayerMask &= ~owner.ReservedRenderingLayerMask;
            addedBit = false;
            // Retain the ownership receipt and borrowers if Unity destruction throws.
            if (copy) Object.Destroy(copy);
            copy = null; original = null; shader = null; renderer = null; filter = null; mesh = null; attributes = null; textures = null;
        }
        public void Dispose()
        {
            if (disposed) return;
            CheckMutation(); if (Registered) Unregister();
            RenderPipelineManager.beginContextRendering -= BeginContext;
            RenderPipelineManager.endContextRendering -= EndContext;
            RenderPipelineManager.beginCameraRendering -= BeginCamera;
            RenderPipelineManager.endCameraRendering -= EndCamera;
            disposed = true;
        }
    }
}
